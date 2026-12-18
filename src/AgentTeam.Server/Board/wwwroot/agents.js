// Agents view (specs/007-board-v2/contracts/board-ui.md "Agents view"): one row per agent with role, CLI, status,
// current task, unread count, open questions and the runner state when it is known. A click opens the agent view.
// Re-rendered from the board view and the open questions. Text only via textContent (R8).

import { el, replaceChildren } from './dom.js';
import { nameOf } from './feed.js';

/** Number of open questions asked by each agent (by name) from the `GET /questions/open` entries. */
export function questionCounts(openQuestions) {
  const counts = new Map();
  for (const { question } of openQuestions) {
    const name = nameOf(question.from);
    counts.set(name, (counts.get(name) ?? 0) + 1);
  }
  return counts;
}

export function createAgents(root, { onOpen }) {
  const list = el('ul', { className: 'agent-rows', testid: 'agent-rows' });
  const empty = el('p', { className: 'empty', testid: 'agents-empty', text: 'No agent has joined yet.' });
  replaceChildren(root, el('h2', { text: 'Agents' }), list, empty);

  function row(agent, counts) {
    const open = () => onOpen(agent.name);
    const item = el(
      'li',
      {
        className: agent.needsAttention ? 'agent-row attention' : 'agent-row',
        testid: `agent-row-${agent.name}`,
        attrs: { tabindex: '0', role: 'link' },
      },
      el('span', { className: 'agent-name', testid: 'agent-row-name', text: agent.name }),
      el('span', { className: 'agent-role', text: agent.role }),
      el('span', { className: 'agent-cli', text: agent.cliKind }),
      el('span', { className: `badge status-${agent.status}`, testid: 'agent-row-status', text: agent.status }),
      el('span', {
        className: agent.currentTasks.length ? 'agent-task' : 'agent-task none',
        testid: 'agent-row-task',
        text: agent.currentTasks.length ? agent.currentTasks.join(', ') : '—',
      }),
      el('span', {
        className: agent.unackedCount > 0 ? 'agent-unread unread' : 'agent-unread',
        testid: 'agent-row-unread',
        text: `${agent.unackedCount} unread`,
      }),
      el('span', {
        className: counts.get(agent.name) ? 'agent-asks unread' : 'agent-asks',
        testid: 'agent-row-questions',
        text: `${counts.get(agent.name) ?? 0} questions`,
      }),
      agent.runnerState
        ? el('span', { className: 'agent-runner', testid: 'agent-row-runner', text: `runner ${agent.runnerState}` })
        : null,
    );
    item.addEventListener('click', open);
    item.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') open();
    });
    return item;
  }

  return {
    setView(view, openQuestions) {
      const counts = questionCounts(openQuestions);
      const agents = [...view.agents].sort((a, b) => a.name.localeCompare(b.name));
      replaceChildren(list, agents.map((agent) => row(agent, counts)));
      empty.hidden = agents.length > 0;
    },
  };
}
