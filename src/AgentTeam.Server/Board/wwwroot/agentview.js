// Agent view (specs/007-board-v2/contracts/board-ui.md "Agent view"): header with name, role, CLI, status, current
// task and reserved files. The questions, turns, live log, messages and commands sections come with US3 (T026).
// Text only via textContent (R8).

import { el, replaceChildren } from './dom.js';

export function createAgentView(root, { onBack }) {
  const back = el('button', { className: 'link', testid: 'av-back', text: '← Agents', attrs: { type: 'button' } });
  back.addEventListener('click', onBack);
  const header = el('header', { className: 'av-header', testid: 'av-header' });
  replaceChildren(root, back, header);

  return {
    /** `agent` is a BoardAgentDto of the board view. */
    setAgent(agent) {
      const files = agent.reservations.flatMap((r) => r.patterns);
      replaceChildren(
        header,
        el('h2', { className: 'av-name', testid: 'av-name', text: agent.name }),
        el(
          'div',
          { className: 'agent-meta' },
          el('span', { text: agent.role, title: 'role' }),
          el('span', { text: agent.cliKind, title: 'CLI' }),
          el('span', { className: `badge status-${agent.status}`, testid: 'av-status', text: agent.status }),
        ),
        el(
          'dl',
          { className: 'agent-facts' },
          el('dt', { text: 'Working on' }),
          el('dd', { testid: 'av-task', text: agent.currentTasks.length ? agent.currentTasks.join(', ') : '—' }),
          el('dt', { text: 'Reserved' }),
          el('dd', { className: files.length ? 'mono' : 'none', testid: 'av-files', text: files.length ? files.join(', ') : '—' }),
        ),
      );
    },
  };
}
