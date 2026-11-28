// Entry point of the web board (specs/002-web-board/contracts/board-ui.md).
// Startup: token from the url fragment → sessionStorage (fragment removed from the address bar), load the board view,
// then follow the event stream from view.lastEventId. Kanban, team panel, feed and task detail plug in later.
// All data is rendered with textContent (CSP, research.md R8).

import { ApiError, UnauthorizedError, createApi } from './api.js';
import { openStream } from './sse.js';

const UNAUTHORIZED_TEXT =
  'This board link is not valid any more. Run `team board --web` in the project folder to get a new one.';
const RECONNECTING_TEXT = 'Connection to the server lost. Reconnecting…';
const RETRY_MS = [1000, 2000, 5000, 10000];

const conn = document.querySelector('[data-testid="conn"]');
const banner = document.querySelector('[data-testid="conn-message"]');
const projectName = document.querySelector('[data-testid="project-name"]');

/** Connection indicator: 'connecting' | 'live' | 'reconnecting' | 'unauthorized'. */
function setConnection(state, message) {
  conn.dataset.state = state;
  conn.textContent = state;
  const text = message ?? (state === 'unauthorized' ? UNAUTHORIZED_TEXT : state === 'reconnecting' ? RECONNECTING_TEXT : '');
  banner.textContent = text;
  banner.hidden = text === '';
}

function projectIdFromPath() {
  const segments = location.pathname.split('/').filter(Boolean);
  return decodeURIComponent(segments[segments.length - 1] ?? '');
}

/** The board token: taken from #token=… (then removed from the address bar) or from this tab's sessionStorage. */
function takeToken(projectId) {
  const key = `agent-team.board-token.${projectId}`;
  const fromFragment = new URLSearchParams(location.hash.slice(1)).get('token');
  if (fromFragment) {
    history.replaceState(history.state, '', location.pathname + location.search);
    try {
      sessionStorage.setItem(key, fromFragment);
    } catch {
      // Storage unavailable: the page still works until it is reloaded.
    }
    return fromFragment;
  }
  try {
    return sessionStorage.getItem(key);
  } catch {
    return null;
  }
}

async function loadView(api) {
  try {
    return await api.get('/board/view');
  } catch (error) {
    // GET board/view is not on every server yet (002 T024): fall back to the project alone, stream from now.
    if (error instanceof ApiError && error.status === 404) {
      return { project: await api.get(''), lastEventId: null };
    }
    throw error;
  }
}

function showView(view) {
  projectName.textContent = view.project.name;
  document.title = `${view.project.name} · Agent Team board`;
}

/** Events for the board modules (kanban, team, feed) as a DOM event: `board:event` with the EventDto as detail. */
function publish(event) {
  document.dispatchEvent(new CustomEvent('board:event', { detail: event }));
}

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function start() {
  const projectId = projectIdFromPath();
  const token = takeToken(projectId);
  if (!projectId || !token) {
    setConnection('unauthorized');
    return;
  }
  const api = createApi(projectId, token);

  let view;
  for (let attempt = 0; view === undefined; attempt += 1) {
    try {
      view = await loadView(api);
    } catch (error) {
      if (error instanceof UnauthorizedError) {
        setConnection('unauthorized');
        return;
      }
      setConnection('reconnecting');
      await delay(RETRY_MS[Math.min(attempt, RETRY_MS.length - 1)]);
    }
  }
  showView(view);

  openStream({
    url: `${api.base}/events/stream`,
    token,
    lastEventId: view.lastEventId ?? null,
    onEvent: publish,
    onState: (state) => setConnection(state),
  });
}

start();
