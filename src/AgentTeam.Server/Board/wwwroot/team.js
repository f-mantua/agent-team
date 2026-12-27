// Team panel: one row per agent (contracts/board-ui.md "Agent row"). Re-rendered from the board view.
// "Needs attention" is decided by the server (BoardAgentDto.needsAttention); the page only shows it.

import { avatar, el, replaceChildren } from './dom.js';

const ATTENTION_TEXT = {
  offline: 'offline',
  unread_not_waiting: 'unread messages, not waiting',
};

export function createTeam(root) {
  const list = el('ul', { className: 'agents', testid: 'team-agents' });
  const empty = el('p', { className: 'empty', text: 'No agent has joined yet.' });
  replaceChildren(root, el('h2', { text: 'Team' }), list, empty);

  function row(agent) {
    const attention = agent.needsAttention;
    const reason = ATTENTION_TEXT[agent.attentionReason] ?? agent.attentionReason ?? 'needs attention';
    return el(
      'li',
      { className: attention ? 'agent attention' : 'agent', testid: `agent-${agent.name}` },
      el(
        'div',
        { className: 'agent-head' },
        avatar(agent.name),
        el('span', { className: 'agent-name', testid: 'agent-name', text: agent.name }),
        el('span', { className: `badge status-${agent.status}`, testid: 'agent-status', text: agent.status }),
      ),
      el(
        'div',
        { className: 'agent-meta' },
        el('span', { text: agent.team, title: 'team' }),
        el('span', { text: agent.role, title: 'role' }),
        el('span', { text: agent.cliKind, title: 'CLI' }),
      ),
      el(
        'dl',
        { className: 'agent-facts' },
        el('dt', { text: 'Working on' }),
        el('dd', {
          testid: 'agent-tasks',
          className: agent.currentTasks.length ? '' : 'none',
          text: agent.currentTasks.length ? agent.currentTasks.join(', ') : '—',
        }),
        el('dt', { text: 'Reserved' }),
        el('dd', {
          testid: 'agent-reservations',
          className: agent.reservations.length ? 'mono' : 'none',
          text: agent.reservations.length ? agent.reservations.flatMap((r) => r.patterns).join(', ') : '—',
        }),
        el('dt', { text: 'Unread' }),
        el('dd', {
          testid: 'agent-unread',
          className: agent.unackedCount > 0 ? 'unread' : '',
          text: String(agent.unackedCount),
        }),
      ),
      attention ? el('p', { className: 'agent-attention', testid: 'agent-attention', text: reason }) : null,
    );
  }

  return {
    setView(view) {
      const agents = [...view.agents].sort(
        (a, b) =>
          Number(b.needsAttention) - Number(a.needsAttention) || a.name.localeCompare(b.name),
      );
      replaceChildren(list, agents.map(row));
      empty.hidden = agents.length > 0;
    },
  };
}
