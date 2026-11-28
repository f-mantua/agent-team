// Entry point of the web board (specs/002-web-board/contracts/board-ui.md).
// Startup: token from the url fragment → sessionStorage (fragment removed from the address bar), load the board view,
// then follow the event stream from view.lastEventId. Every event is re-dispatched on `document` as `board:event`
// (EventDto in `detail`) for the modules; board-relevant events also schedule a throttled board-view refresh, and the
// view is refreshed every 5 s anyway (agent status changes without events, research.md R3).
// All data is rendered with textContent (CSP, research.md R8).

import { UnauthorizedError, createApi } from './api.js';
import { createDetail } from './detail.js';
import { createFeed } from './feed.js';
import { createKanban } from './kanban.js';
import { openStream } from './sse.js';
import { createTeam } from './team.js';

const UNAUTHORIZED_TEXT =
  'This board link is not valid any more. Run `team board --web` in the project folder to get a new one.';
const RECONNECTING_TEXT = 'Connection to the server lost. Reconnecting…';
const RETRY_MS = [1000, 2000, 5000, 10000];
const REFRESH_EVERY_MS = 5000;
const REFRESH_THROTTLE_MS = 1000;
const VIEW_EVENTS = /^(task\.|message\.|agent\.|reservation\.)/;

const conn = document.querySelector('[data-testid="conn"]');
const banner = document.querySelector('[data-testid="conn-message"]');
const projectName = document.querySelector('[data-testid="project-name"]');

let unauthorized = false;

/** Connection indicator: 'connecting' | 'live' | 'reconnecting' | 'unauthorized' (sticky). */
function setConnection(state, message) {
  if (unauthorized) return;
  unauthorized = state === 'unauthorized';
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

/** Events for the board modules as a DOM event: `board:event` with the EventDto as detail. */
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

  /** Runs a call; 401/403 switch the whole page to `unauthorized`. Other errors are returned as null. */
  async function guarded(call) {
    try {
      return await call();
    } catch (error) {
      if (error instanceof UnauthorizedError) setConnection('unauthorized');
      return null;
    }
  }

  let view;
  const detail = createDetail(document.querySelector('[data-testid="task-detail"]'), api, guarded, {
    onUnauthorized: () => setConnection('unauthorized'),
    taskNumber: (id) => view?.tasks.find((t) => t.id === id)?.number ?? id,
  });
  const kanban = createKanban(
    document.querySelector('[data-testid="kanban"]'),
    {
      team: document.querySelector('[data-testid="filter-team"]'),
      assignee: document.querySelector('[data-testid="filter-assignee"]'),
      hideDone: document.querySelector('[data-testid="filter-hide-done"]'),
    },
    { onOpen: (number) => detail.open(number) },
  );

  const team = createTeam(document.querySelector('[data-testid="team"]'));
  const feed = createFeed(document.querySelector('[data-testid="feed"]'), api, guarded);

  function showView(next) {
    view = next;
    projectName.textContent = view.project.name;
    document.title = `${view.project.name} · Agent Team board`;
    kanban.setView(view);
    team.setView(view);
    feed.setAgents(view.agents.map((a) => a.name));
  }

  // Board view: initial load with retry, then a refresh every 5 s and (throttled) after relevant events.
  for (let attempt = 0; view === undefined; attempt += 1) {
    try {
      showView(await api.get('/board/view'));
    } catch (error) {
      if (error instanceof UnauthorizedError) {
        setConnection('unauthorized');
        return;
      }
      setConnection('reconnecting');
      await delay(RETRY_MS[Math.min(attempt, RETRY_MS.length - 1)]);
    }
  }

  let refreshing = false;
  let refreshTimer = null;
  let lastRefresh = Date.now();
  async function refresh() {
    refreshTimer = null;
    if (refreshing || unauthorized) return;
    refreshing = true;
    lastRefresh = Date.now();
    const next = await guarded(() => api.get('/board/view'));
    refreshing = false;
    if (next) showView(next);
  }
  function scheduleRefresh() {
    if (refreshTimer !== null) return;
    refreshTimer = setTimeout(refresh, Math.max(0, REFRESH_THROTTLE_MS - (Date.now() - lastRefresh)));
  }
  const interval = setInterval(() => {
    if (unauthorized) clearInterval(interval);
    else refresh();
  }, REFRESH_EVERY_MS);

  /** task.created / task.updated: re-fetch that task and show it at once (open dependencies come with the refresh). */
  async function applyTask(taskId) {
    const task = await guarded(() => api.get(`/tasks/${encodeURIComponent(taskId)}`));
    if (!task) return;
    const previous = view.tasks.find((t) => t.id === task.id);
    const merged = { ...task, openDependencies: previous?.openDependencies ?? [] };
    delete merged.history;
    view = { ...view, tasks: previous ? view.tasks.map((t) => (t.id === task.id ? merged : t)) : [...view.tasks, merged] };
    kanban.setView(view);
  }

  document.addEventListener('board:event', ({ detail: event }) => {
    if ((event.kind === 'task.created' || event.kind === 'task.updated') && event.subjectId) applyTask(event.subjectId);
    if (VIEW_EVENTS.test(event.kind)) scheduleRefresh();
  });

  await feed.start();

  let stream = null;
  stream = openStream({
    url: `${api.base}/events/stream`,
    token,
    lastEventId: view.lastEventId ?? null,
    onEvent: publish,
    onState: (state) => {
      setConnection(state);
      if (unauthorized) stream?.close();
    },
  });
}

start();
