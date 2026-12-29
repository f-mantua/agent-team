import { createWriter } from "./writer.js";
// Entry point of the web board (specs/002-web-board/contracts/board-ui.md, specs/006-team-console/contracts/board-switcher.md).
// Startup: tokens from the url fragment (#token=<current>&p=<pid>.<token>,…) → sessionStorage (fragment removed from the
// address bar), load the board view, then follow the event stream from view.lastEventId. Every event is re-dispatched
// on `document` as `board:event` (EventDto in `detail`) for the modules; board-relevant events also schedule a throttled
// board-view refresh, and the view is refreshed every 5 s anyway (agent status changes without events, research.md R3).
// Project switcher (006 US5): the other projects of the link are in a <select> in the header (hidden with one project);
// switching stops the event stream, points the api at the other project and its token, loads its view and restarts the
// stream. A token the server refuses (401/403) removes its project from the switcher.
// All data is rendered with textContent (CSP, research.md R8).

import { createAgentView } from './agentview.js';
import { createAgents } from './agents.js';
import { UnauthorizedError, createApi } from './api.js';
import { createDetail } from './detail.js';
import { createPermissions } from './permissions.js';
import { createFeed } from './feed.js';
import { createKanban } from './kanban.js';
import { createQuestionsView, timeIsUp } from './questions.js';
import { createRouter, parsePath } from './router.js';
import { openStream } from './sse.js';
import { createTeam } from './team.js';

const UNAUTHORIZED_TEXT =
  'This board link is not valid any more. Run `team board --web` in the project folder to get a new one.';
const RECONNECTING_TEXT = 'Connection to the server lost. Reconnecting…';
const RETRY_MS = [1000, 2000, 5000, 10000];
const REFRESH_EVERY_MS = 5000;
const REFRESH_THROTTLE_MS = 1000;
const VIEW_EVENTS = /^(task\.|message\.|agent\.|reservation\.|question\.)/;
const TOKEN_KEY = (projectId) => `agent-team.board-token.${projectId}`;
const PROJECTS_KEY = 'agent-team.board-projects';
const SAFE_VALUE = /^[A-Za-z0-9_-]+$/;

const conn = document.querySelector('[data-testid="conn"]');
const banner = document.querySelector('[data-testid="conn-message"]');
const projectName = document.querySelector('[data-testid="project-name"]');
const switcher = document.querySelector('[data-testid="project-switcher"]');

let unauthorized = false;

/** Connection indicator: 'connecting' | 'live' | 'reconnecting' | 'unauthorized' (sticky until another project is loaded). */
function setConnection(state, message) {
  if (unauthorized) return;
  unauthorized = state === 'unauthorized';
  conn.dataset.state = state;
  conn.textContent = state;
  const text = message ?? (state === 'unauthorized' ? UNAUTHORIZED_TEXT : state === 'reconnecting' ? RECONNECTING_TEXT : '');
  banner.textContent = text;
  banner.hidden = text === '';
}

function resetConnection() {
  unauthorized = false;
  setConnection('connecting');
}

const SECTIONS = {
  board: document.querySelector('[data-testid="board"]'),
  tasks: document.querySelector('.tasks'),
  team: document.querySelector('[data-testid="team"]'),
  feed: document.querySelector('[data-testid="feed"]'),
  questions: document.querySelector('[data-testid="questions"]'),
  agents: document.querySelector('[data-testid="agents"]'),
  agentView: document.querySelector('[data-testid="agent-view"]'),
};
const navItems = [...document.querySelectorAll('nav [data-view]')];
const questionsCount = document.querySelector('[data-testid="nav-questions-count"]');

/** Which sections each view shows (the overview is the 002 page). */
const VISIBLE = {
  overview: ['tasks', 'team', 'feed'],
  kanban: ['tasks'],
  feed: ['feed'],
  questions: ['questions'],
  agents: ['agents'],
  agent: ['agentView'],
};

// ---------- tokens of the projects of this tab (sessionStorage; in memory when storage is unavailable) ----------

function storageGet(key) {
  try {
    return sessionStorage.getItem(key);
  } catch {
    return null;
  }
}

function storageSet(key, value) {
  try {
    sessionStorage.setItem(key, value);
  } catch {
    // Storage unavailable: the page still works until it is reloaded.
  }
}

function storageRemove(key) {
  try {
    sessionStorage.removeItem(key);
  } catch {
    // Nothing to remove from.
  }
}

/** The projects of this tab, in the order of the link: `tokens` by project id, `names` once known (from board/view). */
const registry = { order: [], tokens: new Map(), names: new Map() };

function saveOrder() {
  storageSet(PROJECTS_KEY, JSON.stringify(registry.order));
}

function remember(projectId, token) {
  registry.tokens.set(projectId, token);
  if (!registry.order.includes(projectId)) registry.order.push(projectId);
  storageSet(TOKEN_KEY(projectId), token);
  saveOrder();
}

const WRITE_KEY = (id) => `agent-team.write-token.${id}`;
const ANSWER_KEY = (projectId) => `agent-team.answer-token.${projectId}`;

/** The answer token of a project, if the link had one (null otherwise); read from the tab's storage. */
function answerTokenOf(projectId) {
  const stored = storageGet(ANSWER_KEY(projectId));
  return stored && SAFE_VALUE.test(stored) ? stored : null;
}

function rememberAnswer(projectId, answerToken) {
  storageSet(ANSWER_KEY(projectId), answerToken);
}

function forgetAnswer(projectId) {
  storageRemove(ANSWER_KEY(projectId));
}

function forget(projectId) {
  forgetAnswer(projectId);
  storageRemove(WRITE_KEY(projectId));
  registry.tokens.delete(projectId);
  registry.names.delete(projectId);
  registry.order = registry.order.filter((id) => id !== projectId);
  storageRemove(TOKEN_KEY(projectId));
  saveOrder();
}

/** Forgets every project token this tab stored (the link that carries a fragment starts the registry again). */
function clearStoredRegistry() {
  try {
    const parsed = JSON.parse(storageGet(PROJECTS_KEY) ?? '[]');
    if (Array.isArray(parsed)) {
      for (const id of parsed) {
        if (typeof id !== 'string' || !SAFE_VALUE.test(id)) continue;
        storageRemove(TOKEN_KEY(id));
        storageRemove(ANSWER_KEY(id)); // 007: the answer token of an earlier link goes with its board token
        storageRemove(WRITE_KEY(id));
      }
    }
  } catch {
    // A damaged list: nothing known to remove.
  }
  storageRemove(PROJECTS_KEY);
}

function loadRegistry() {
  let ids = [];
  try {
    const parsed = JSON.parse(storageGet(PROJECTS_KEY) ?? '[]');
    if (Array.isArray(parsed)) ids = parsed.filter((id) => typeof id === 'string' && SAFE_VALUE.test(id));
  } catch {
    // A damaged list: only the projects of the link are known.
  }
  for (const id of ids) {
    const token = storageGet(TOKEN_KEY(id));
    if (token) {
      registry.tokens.set(id, token);
      registry.order.push(id);
    }
  }
}

/**
 * Reads the fragment once (then removes it from the address bar): `token` is the current project's, `p` the others
 * as `<projectId>.<token>` separated by commas. Anything that is not made of url-safe characters is ignored.
 */
function takeFragment(projectId) {
  const params = new URLSearchParams(location.hash.slice(1));
  const token = params.get('token');
  const write = params.get("write");
  const answer = params.get('answer');
  const others = (params.get('p') ?? '').split(',').filter(Boolean);
  if (token || others.length > 0 || answer || write) {
    // A fresh link replaces what this tab knew: the projects of an older link and the answer tokens kept for them must not
    // survive in it. The registry is restored from the tab only on a reload or a visit without a fragment.
    clearStoredRegistry();
    forgetAnswer(projectId);
    storageRemove(WRITE_KEY(projectId));
    history.replaceState(history.state, '', location.pathname + location.search);
  } else {
    loadRegistry();
  }
  if (token) remember(projectId, token);
  // 007: the answer token (research.md R2) is kept apart from the board token and only for the project of the link.
  if (token && write && SAFE_VALUE.test(write)) storageSet(WRITE_KEY(projectId), write);
  if (token && answer && SAFE_VALUE.test(answer)) rememberAnswer(projectId, answer);
  for (const entry of others) {
    const dot = entry.indexOf('.');
    const id = entry.slice(0, dot);
    const otherToken = entry.slice(dot + 1);
    if (dot > 0 && SAFE_VALUE.test(id) && SAFE_VALUE.test(otherToken)) remember(id, otherToken);
  }
  return registry.tokens.get(projectId) ?? null;
}

/** Events for the board modules as a DOM event: `board:event` with the EventDto as detail. */
function publish(event) {
  document.dispatchEvent(new CustomEvent('board:event', { detail: event }));
}

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * True when the address bar carries a link's fragment (`token` or `p`): every capability read from the fragment is
 * taken by `takeFragment` at load, and nothing else may read it.
 */
function hasLinkFragment() {
  const params = new URLSearchParams(location.hash.slice(1));
  return Boolean(params.get("write")) || Boolean(params.get("token")) || Boolean(params.get('p')) || Boolean(params.get('answer'));
}

// A link opened in a tab that already shows the same board path changes only the hash: the page is not loaded again, so
// the fragment would stay visible and the old tokens would stay active. Load the page again instead of patching the old
// state: `takeFragment` then replaces everything the fragment carries (the tab's registry, the tokens in use, every
// capability read from the fragment) and removes it from the address bar. A capability added to the fragment (the
// answer token, 007) is handled there, in one place, for both paths.
window.addEventListener('hashchange', () => {
  if (hasLinkFragment()) location.reload();
});

async function start() {
  let currentId = parsePath(location.pathname).projectId;
  const token = takeFragment(currentId);
  if (!currentId || !token) {
    setConnection('unauthorized');
    return;
  }
  const api = createApi(currentId, token, answerTokenOf(currentId));
  const writer = createWriter(api);

  // `run` identifies the loaded project: whatever a previous project still has in flight is ignored when it answers.
  let run = 0;
  let view;
  let stopProject = () => {};

  function onUnauthorized(projectId) {
    // The token no longer works: the project leaves the switcher (the current one stays in it until the user moves on).
    const name = registry.names.get(projectId);
    forget(projectId);
    if (projectId === currentId) {
      if (name) registry.names.set(projectId, name);
      setConnection('unauthorized');
    }
    renderSwitcher();
  }

  /** Runs a call; 401/403 switch the page to `unauthorized`. Other errors are returned as null. */
  async function guarded(call) {
    const mine = run;
    const projectId = currentId;
    try {
      return await call();
    } catch (error) {
      if (error instanceof UnauthorizedError && mine === run) onUnauthorized(projectId);
      return null;
    }
  }

  function renderSwitcher() {
    const ids = registry.order.includes(currentId) ? registry.order : [currentId, ...registry.order];
    const shown = ids.filter((id) => id === currentId || registry.names.has(id));
    switcher.replaceChildren(
      ...shown.map((id) => {
        const option = document.createElement('option');
        option.value = id;
        option.textContent = registry.names.get(id) ?? id;
        return option;
      }),
    );
    switcher.value = currentId;
    switcher.hidden = shown.length < 2;
  }

  const detail = createDetail(document.querySelector('[data-testid="task-detail"]'), api, guarded, {
    onUnauthorized: () => onUnauthorized(currentId),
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

  // ---------- views (007 US2): the menu, the router and the sections each view shows ----------

  /** Open questions of the project (`GET /questions/open`, oldest first); the count in the menu and the agent rows use it. */
  let openQuestions = [];

  const router = createRouter({ projectId: () => currentId, onRoute: (route) => applyRoute(route) });
  const agents = createAgents(SECTIONS.agents, { onOpen: (name) => router.go({ view: 'agent', agent: name }) });
  let agentView = null; // created below, once the question handlers exist

  for (const item of navItems) {
    item.addEventListener('click', (event) => {
      event.preventDefault();
      router.go({ view: item.dataset.view });
    });
  }

  function agentNamed(name) {
    return view?.agents.find((a) => a.name === name);
  }

  function applyRoute(route) {
    // An agent that is not in this project (switcher, old link): the list of agents.
    if (route.view === 'agent' && view && !agentNamed(route.agent)) {
      router.go({ view: 'agents' }, { replace: true });
      return;
    }
    const shown = VISIBLE[route.view] ?? VISIBLE.overview;
    for (const [name, section] of Object.entries(SECTIONS)) {
      if (name !== 'board') section.hidden = !shown.includes(name);
    }
    SECTIONS.board.dataset.view = route.view;
    SECTIONS.feed.dataset.testid = route.view === 'feed' ? 'feed-full' : 'feed';
    const current = route.view === 'agent' ? 'agents' : route.view;
    for (const item of navItems) {
      item.href = router.href({ view: item.dataset.view });
      if (item.dataset.view === current) item.setAttribute('aria-current', 'page');
      else item.removeAttribute('aria-current');
    }
    if (route.view === 'agents' && view) loadUsage();
    if (route.view === 'agent' && view) agentView?.show(agentNamed(route.agent), openQuestions, answerMode() === 'answer');
    else agentView?.leave();
  }

  /** True once the server refused the answer token of this project during this visit (the page turns read-only). */
  let answerRefused = false;

  const answerMode = () => (api.answerToken ? 'answer' : answerRefused ? 'expired' : 'readonly');

  // The same handlers for the Questions view and the questions of the agent view.
  const questionHandlers = {
    answer: (id, text) => api.answer(id, text),
    onAnswered: (id) => {
      showQuestions(openQuestions.filter((item) => item.question.id !== id));
      loadQuestions();
    },
    onUnauthorized: () => {
      api.dropAnswerToken();
      forgetAnswer(currentId);
      answerRefused = true;
      permissions.disable();
      showQuestions(openQuestions);
    },
    onStale: () => loadQuestions(),
    // A permission ran out of time: the count and the lists follow at once (FR-002), the server's list catches up later.
    onExpired: (ids) => {
      const next = openQuestions.filter((item) => !ids.includes(item.question.id));
      if (next.length !== openQuestions.length) showQuestions(next);
    },
  };
  const permissions = createPermissions(document.querySelector('#permissions'), api, guarded, feed, questionHandlers.onUnauthorized);
  const questionsView = createQuestionsView(SECTIONS.questions, questionHandlers);
  agentView = createAgentView(SECTIONS.agentView, {
    api,
    guarded,
    questions: questionHandlers,
    onBack: () => router.go({ view: 'agents' }),
    // The agent's runner log, live (007 US3): its own stream with `include=runner`; only runner events are passed on.
    openStream: (agent, onLive) =>
      openStream({
        url: `${api.base}/events/stream?include=runner&agent=${encodeURIComponent(agent)}`,
        token: api.token,
        lastEventId: null,
        onEvent: (event) => {
          if (event.kind.startsWith('runner.')) publish(event);
        },
        onState: (state) => {
          if (state === 'live') onLive();
        },
      }),
  });

  function showQuestions(all) {
    // Filtered first: the stored list, the count, the empty text and the rows must all say the same (a stale server list
    // still holding a permission whose time is up must not bring back a count the rows do not have).
    const now = Date.now();
    const next = all.filter((item) => !timeIsUp(item, now));
    openQuestions = next;
    questionsCount.textContent = String(next.length);
    questionsCount.hidden = next.length === 0;
    questionsView.setQuestions(next, answerMode());
    if (view) agents.setView(view, openQuestions);
    if (view && router.route.view === 'agent') {
      const agent = agentNamed(router.route.agent);
      if (agent) agentView.show(agent, openQuestions, answerMode() === 'answer');
    }
  }

  /** The open questions; a server without the endpoint (or a failure) keeps what was shown. */
  async function loadQuestions() {
    const mine = run;
    const result = await guarded(() => api.get('/questions/open'));
    if (result && mine === run && Array.isArray(result.questions)) showQuestions(result.questions);
  }

  // Keep the optional usage request independent of status refresh and discard late replies after project changes.
  let usageRun;
  async function loadUsage() {
    const mine = run;
    if (usageRun === mine) return;
    usageRun = mine;
    const snapshot = await guarded(() => api.get('/usage'));
    if (mine !== run) return;
    usageRun = undefined;
    agents.setUsage(snapshot);
  }

  function showView(next) {
    const first = view === undefined;
    view = next;
    registry.names.set(currentId, view.project.name);
    projectName.textContent = view.project.name;
    document.title = `${view.project.name} · Agent Team board`;
    kanban.setView(view);
    team.setView(view);
    writer.setView(view);
    detail.setAgents(view.agents);
    agents.setView(view, openQuestions);
    feed.setAgents(view.agents.map((a) => a.name));
    renderSwitcher();
    if (first) applyRoute(router.route);
    else if (router.route.view === 'agent') applyRoute(router.route);
  }

  /** task.created / task.updated: re-fetch that task and show it at once (open dependencies come with the refresh). */
  async function applyTask(taskId) {
    const mine = run;
    const task = await guarded(() => api.get(`/tasks/${encodeURIComponent(taskId)}`));
    if (!task || mine !== run || !view) return;
    const previous = view.tasks.find((t) => t.id === task.id);
    const merged = { ...task, openDependencies: previous?.openDependencies ?? [] };
    delete merged.history;
    view = { ...view, tasks: previous ? view.tasks.map((t) => (t.id === task.id ? merged : t)) : [...view.tasks, merged] };
    kanban.setView(view);
  }

  let scheduleRefresh = () => {};
  document.addEventListener('board:event', ({ detail: event }) => {
    if ((event.kind === 'task.created' || event.kind === 'task.updated') && event.subjectId) applyTask(event.subjectId);
    if (VIEW_EVENTS.test(event.kind)) scheduleRefresh();
  });

  /** Loads the project `currentId` with its token and follows it; a switch stops it (`stopProject`) and starts another. */
  async function loadProject() {
    stopProject();
    stopProject = () => {};
    const mine = ++run;
    const projectId = currentId;
    api.use(projectId, registry.tokens.get(projectId), answerTokenOf(projectId));
    writer.reset();
    answerRefused = false;
    detail.close();
    feed.reset();
    permissions.reset();
    view = undefined;
    agents.setUsage(null);
    agentView.leave();
    showQuestions([]);
    resetConnection();
    renderSwitcher();

    async function readView() {
      const start = performance.now();
      const next = await api.get('/board/view');
      if (mine === run && next.project.id === projectId) {
        permissions.syncClock(next.generatedAt, (start + performance.now()) / 2);
      }
      return next;
    }

    // Board view: initial load with retry, then a refresh every 5 s and (throttled) after relevant events.
    for (let attempt = 0; view === undefined; attempt += 1) {
      try {
        const next = await readView();
        if (mine !== run) return;
        if (next.project.id !== projectId) throw new Error("Unexpected board project");
        api.use(projectId, registry.tokens.get(projectId), answerTokenOf(projectId), storageGet(WRITE_KEY(projectId)));
        writer.reset(next.project);
        showView(next);
      } catch (error) {
        if (mine !== run) return;
        if (error instanceof UnauthorizedError) {
          onUnauthorized(projectId);
          return;
        }
        setConnection('reconnecting');
        await delay(RETRY_MS[Math.min(attempt, RETRY_MS.length - 1)]);
        if (mine !== run) return;
      }
    }

    permissions.start();
    loadQuestions();
    let refreshing = false;
    let refreshTimer = null;
    let lastRefresh = Date.now();
    async function refresh() {
      refreshTimer = null;
      if (refreshing || unauthorized || mine !== run) return;
      refreshing = true;
      if (router.route.view === 'agents') loadUsage();
      lastRefresh = Date.now();
      const [next] = await Promise.all([guarded(readView), loadQuestions()]);
      refreshing = false;
      if (next && mine === run) showView(next);
    }
    scheduleRefresh = () => {
      if (mine !== run || refreshTimer !== null) return;
      refreshTimer = setTimeout(refresh, Math.max(0, REFRESH_THROTTLE_MS - (Date.now() - lastRefresh)));
    };
    const interval = setInterval(() => {
      if (unauthorized || mine !== run) clearInterval(interval);
      else {
        permissions.refresh();
        refresh();
      }
    }, REFRESH_EVERY_MS);
    let stream = null;
    stopProject = () => {
      clearInterval(interval);
      if (refreshTimer !== null) clearTimeout(refreshTimer);
      refreshTimer = null;
      stream?.close();
    };

    await feed.start();
    if (mine !== run) return;

    stream = openStream({
      url: `${api.base}/events/stream`,
      token: api.token,
      lastEventId: view.lastEventId ?? null,
      onEvent: (event) => {
        if (mine === run) publish(event);
      },
      onState: (state) => {
        if (mine !== run) return;
        if (state === 'unauthorized') onUnauthorized(projectId);
        else setConnection(state);
        if (unauthorized) stream?.close();
      },
    });
  }

  /** The names of the other projects, each with its own token; refused tokens drop their project, failures hide it. */
  async function loadOtherNames() {
    await Promise.all(
      registry.order
        .filter((id) => id !== currentId)
        .map(async (id) => {
          try {
            const other = await createApi(id, registry.tokens.get(id)).get('/board/view');
            registry.names.set(id, other.project.name);
          } catch (error) {
            if (error instanceof UnauthorizedError) forget(id);
          }
          renderSwitcher();
        }),
    );
  }

  switcher.addEventListener('change', () => {
    const next = switcher.value;
    if (!next || next === currentId || !registry.tokens.has(next)) return;
    currentId = next;
    // The same view of the other project (an agent that is not there falls back to the agents list once it is loaded).
    history.replaceState(history.state, '', router.href(router.route));
    loadProject();
  });

  router.start();
  renderSwitcher();
  loadOtherNames();
  await loadProject();
}

start();
