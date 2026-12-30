// Routes of the web board (specs/007-board-v2/contracts/board-ui.md "Routes"): the views live under the project,
// `/board/{pid}` (overview) · `/attention` · `/kanban` · `/questions` · `/agents` · `/agents/{name}` · `/feed`. The server gives the
// same page for every sub-path; this module decides the view from `location.pathname`, moves with pushState and
// follows back/forward. Anything it does not know is the overview. A token is never part of a path.

const VIEWS = ['attention', 'kanban', 'questions', 'agents', 'feed'];
const SAFE_NAME = /^[A-Za-z0-9_-]+$/;

/** `{ projectId, view, agent? }` of a pathname; `view` is 'overview' | 'attention' | 'kanban' | 'questions' | 'agents' | 'agent' | 'feed'. */
export function parsePath(pathname) {
  const segments = pathname.split('/').filter(Boolean);
  let projectId = '';
  try {
    projectId = decodeURIComponent(segments[1] ?? '');
  } catch {
    // A broken escape: no project, the page shows the unauthorized text.
  }
  const rest = segments.slice(2);
  if (rest.length === 1 && VIEWS.includes(rest[0])) return { projectId, view: rest[0] };
  if (rest.length === 2 && rest[0] === 'agents') {
    try {
      const agent = decodeURIComponent(rest[1]);
      if (SAFE_NAME.test(agent)) return { projectId, view: 'agent', agent };
    } catch {
      // Falls through to the overview.
    }
  }
  return { projectId, view: 'overview' };
}

/** The pathname of a route in a project (overview has no suffix, so the address stays what it was before 007). */
export function pathFor(projectId, route) {
  const base = `/board/${encodeURIComponent(projectId)}`;
  if (route.view === 'agent' && route.agent) return `${base}/agents/${encodeURIComponent(route.agent)}`;
  return route.view === 'overview' || !VIEWS.includes(route.view) ? base : `${base}/${route.view}`;
}

/**
 * Keeps the current route and tells `onRoute(route)` about every change. `projectId()` is the project shown now (it
 * changes with the switcher), so links and addresses always point at it.
 */
export function createRouter({ projectId, onRoute }) {
  let route = parsePath(location.pathname);

  function apply(next) {
    route = next;
    onRoute(route);
  }

  window.addEventListener('popstate', () => apply(parsePath(location.pathname)));

  return {
    get route() {
      return route;
    },
    /** Shows `next` and records it in the history (`replace`: instead of adding an entry). */
    go(next, { replace = false } = {}) {
      const path = pathFor(projectId(), next);
      if (replace) history.replaceState(history.state, '', path);
      else if (path !== location.pathname) history.pushState(history.state, '', path);
      apply(parsePath(path));
    },
    /** The address of a route, for `href`. */
    href: (next) => pathFor(projectId(), next),
    /** Applies the route of the address bar without touching it (first load). */
    start() {
      const canonical = pathFor(projectId(), route);
      if (canonical !== location.pathname) history.replaceState(history.state, '', canonical);
      apply(route);
    },
  };
}
