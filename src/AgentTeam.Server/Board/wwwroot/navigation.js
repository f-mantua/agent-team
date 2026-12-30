export const SECTIONS = {
  board: document.querySelector('[data-testid="board"]'),
  attention: document.querySelector('[data-testid="attention"]'),
  tasks: document.querySelector('.tasks'),
  team: document.querySelector('[data-testid="team"]'),
  feed: document.querySelector('[data-testid="feed"]'),
  questions: document.querySelector('[data-testid="questions"]'),
  agents: document.querySelector('[data-testid="agents"]'),
  agentView: document.querySelector('[data-testid="agent-view"]'),
};
const navItems = [...document.querySelectorAll('nav [data-view]')];

/** Which sections each view shows (the overview is the 002 page). */
const VISIBLE = {
  overview: ['tasks', 'team', 'feed'],
  attention: ['attention'],
  kanban: ['tasks'],
  feed: ['feed'],
  questions: ['questions'],
  agents: ['agents'],
  agent: ['agentView'],
};

export function bindNavigation(router) {
  for (const item of navItems) {
    item.addEventListener('click', (event) => {
      event.preventDefault();
      router.go({ view: item.dataset.view });
    });
  }

  return route => {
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
  };
}
