// Kanban: one column per task status, one card per task (contracts/board-ui.md "Card"), plus the
// team / assignee / "hide done" filters. Re-rendered from the board view; data only via textContent.

import { age, avatar, el, replaceChildren, setOptions, tone } from './dom.js';

export const STATUSES = ['todo', 'doing', 'review', 'blocked', 'done'];

/**
 * root: the kanban container; filters: { team, assignee, hideDone } form controls.
 * onOpen(number): a card was activated (click / Enter).
 */
export function createKanban(root, filters, { onOpen } = {}) {
  let view = null;

  const total = document.querySelector('#task-count');
  const columns = new Map(
    STATUSES.map((status) => {
      const count = el('span', { className: 'count', testid: 'column-count' });
      const list = el('div', { className: 'cards' });
      const note = el('p', { className: 'column-note', hidden: true });
      const column = el(
        'section',
        { className: `column column-${status}`, testid: `column-${status}` },
        el('h2', {}, el('span', { text: status === 'todo' ? 'To do' : status }), count),
        list,
        note,
      );
      return [status, { column, count, list, note }];
    }),
  );
  replaceChildren(root, [...columns.values()].map((c) => c.column));

  for (const control of [filters.team, filters.assignee, filters.hideDone]) {
    control.addEventListener('change', () => render());
  }

  function activate(event) {
    const card = event.target.closest('[data-number]');
    if (card && onOpen) onOpen(card.dataset.number);
  }
  root.addEventListener('click', activate);
  root.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      activate(event);
    }
  });

  function updateFilterOptions() {
    const teams = new Set(view.teams.map((t) => t.name));
    for (const task of view.tasks) if (task.team) teams.add(task.team);
    setOptions(filters.team, [{ value: '', label: 'All teams' }, ...[...teams].sort().map((t) => ({ value: t, label: t }))]);

    const people = new Set(view.agents.map((a) => a.name));
    for (const task of view.tasks) if (task.assignee) people.add(task.assignee);
    setOptions(filters.assignee, [
      { value: '', label: 'Everyone' },
      { value: '-', label: 'Unassigned' },
      ...[...people].sort().map((name) => ({ value: name, label: name })),
    ]);
  }

  function visible(task) {
    const team = filters.team.value;
    if (team && (task.team ?? 'default') !== team) return false;
    const assignee = filters.assignee.value;
    if (assignee === '-' && task.assignee) return false;
    if (assignee && assignee !== '-' && task.assignee !== assignee) return false;
    return true;
  }

  function card(task) {
    const deps = task.openDependencies ?? [];
    return el(
      'article',
      {
        className: `card status-${task.status}`,
        testid: `card-${task.number}`,
        dataset: { number: task.number },
        attrs: { tabindex: '0', role: 'button', 'aria-label': `${task.number} ${task.title}` },
      },
      el(
        'header',
        {},
        el('span', { className: 'card-number', testid: 'card-number', text: task.number }),
        task.team && task.team !== 'default'
          ? el('span', { className: 'card-team', dataset: { tone: tone(task.team) }, text: task.team })
          : null,
      ),
      el('p', { className: 'card-title', testid: 'card-title', text: task.title }),
      task.status === 'blocked' && task.blockedReason
        ? el('p', { className: 'card-blocked', testid: 'card-blocked', text: `Blocked: ${task.blockedReason}` })
        : null,
      el(
        'footer',
        {},
        task.assignee ? avatar(task.assignee) : null,
        el('span', {
          className: task.assignee ? 'card-assignee' : 'card-assignee unassigned',
          testid: 'card-assignee',
          text: task.assignee ?? 'unassigned',
        }),
        el('span', {
          className: 'card-age',
          testid: 'card-age',
          text: age(task.statusChangedAt ?? task.updatedAt),
          title: `in ${task.status} since ${new Date(task.statusChangedAt ?? task.updatedAt).toLocaleString()}`,
        }),
        deps.length > 0 ? el('span', { className: 'card-deps', testid: 'card-deps', text: `waits on ${deps.join(', ')}` }) : null,
        task.commentCount > 0
          ? el('span', {
              className: 'card-comments',
              testid: 'card-comments',
              text: `💬 ${task.commentCount}`,
              title: `${task.commentCount} ${task.commentCount === 1 ? 'comment' : 'comments'}`,
            })
          : null,
      ),
    );
  }

  function render() {
    if (!view) return;
    const byStatus = new Map(STATUSES.map((s) => [s, []]));
    for (const task of view.tasks) {
      if (visible(task)) byStatus.get(task.status)?.push(task);
    }
    const hideDone = filters.hideDone.checked;
    let count = 0;
    for (const [status, parts] of columns) {
      const tasks = byStatus.get(status).sort((a, b) => numberOf(a) - numberOf(b));
      const hidden = status === 'done' && hideDone;
      if (!hidden) count += tasks.length;
      parts.count.textContent = String(tasks.length);
      replaceChildren(parts.list, hidden ? [] : tasks.map(card));
      parts.note.hidden = !(hidden && tasks.length > 0);
      parts.note.textContent = `${tasks.length} done ${tasks.length === 1 ? 'task' : 'tasks'} hidden`;
      parts.column.classList.toggle('collapsed', hidden);
    }
    total.textContent = count === 1 ? '1 task' : count + ' tasks';
  }

  return {
    /** Shows a (new) board view. */
    setView(next) {
      view = next;
      updateFilterOptions();
      render();
    },
    render,
  };
}

function numberOf(task) {
  return Number.parseInt(String(task.number).replace(/^T-/, ''), 10) || 0;
}
