// Agents view (specs/007-board-v2/contracts/board-ui.md "Agents view"): one row per agent with role, CLI, status,
// current task, unread count, open questions and the runner state when it is known. A click opens the agent view.
// Re-rendered from the board view and the open questions. Text only via textContent (R8).

import { avatar, el, escapeText, replaceChildren } from './dom.js';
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

const dollars = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 8 });

function utc(iso) {
  return new Date(iso).toISOString().slice(0, 19).replace('T', ' ') + ' UTC';
}

// The server accounts for overlapping categories and unpriced turns. Never recompute totals from the visible rows.
function usageLine(summary, project = false) {
  if (!summary) return el('span', { className: 'usage', text: 'Usage unavailable' });
  const { tokens, coverage, turnsToday, turnsLastHour } = summary;
  function metric(key, label, format = (n) => label + ' ' + n.toLocaleString('en-US')) {
    const value = tokens[key] ?? summary[key];
    if (value == null || coverage[key] === 'unknown') return label + ' unknown';
    return format(value) + (coverage[key] === 'partial' ? ' (partial)' : '');
  }

  return el('div', { className: 'usage' },
    el('strong', { text: metric('total', 'Tokens', (n) => n.toLocaleString('en-US') + ' tokens') }),
    el('strong', { text: metric('estimatedUsd', 'Cost', (n) => dollars.format(n) + ' estimated') }),
    el('span', { text: `${turnsToday} ${turnsToday === 1 ? 'turn' : 'turns'} today · ${turnsLastHour} last hour` }),
    el('span', { text: metric('contextTokens', project ? 'Max context' : 'Context') }),
    el('span', { className: 'usage-detail', text: [
      metric('input', 'Input'), metric('cacheRead', 'Cache read'), metric('cacheWrite', 'Cache write'), metric('output', 'Output'),
    ].join(' · ') }),
    ...summary.holds.map(({ reason, retryAt }) => el('span', {
      className: 'usage-hold', text: 'Paused · ' + escapeText(reason) + (retryAt ? ' until ' + utc(retryAt) : ''),
    })),
  );
}

export function createAgents(root, { onOpen }) {
  const list = el('ul', { className: 'agent-rows', testid: 'agent-rows' });
  const empty = el('p', { className: 'empty', testid: 'agents-empty', text: 'No agent has joined yet.' });
  const project = el('div', { className: 'project-usage', testid: 'project-usage' });
  const usageRows = new Map();
  let byAgent = new Map();
  replaceChildren(root, el('h2', { text: 'Agents' }), project, list, empty);

  function row(agent, counts) {
    const open = () => onOpen(agent.name);
    const pending = counts.get(agent.name) ?? 0;
    const item = el(
      'li',
      {
        className: agent.needsAttention ? 'agent-row attention' : 'agent-row',
        testid: `agent-row-${agent.name}`,
        attrs: { tabindex: '0', role: 'link' },
      },
      avatar(agent.name),
      el('span', { className: 'agent-name', testid: 'agent-row-name', text: agent.name }),
      el('div', { className: 'agent-info' },
        el('span', { className: 'agent-role', text: agent.role }),
        el('span', { className: 'agent-cli', text: agent.cliKind }),
      ),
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
        className: pending ? 'agent-asks unread' : 'agent-asks',
        testid: 'agent-row-questions',
        text: pending === 1 ? '1 question' : `${pending} questions`,
      }),
      agent.runnerState
        ? el('span', { className: 'agent-runner', testid: 'agent-row-runner', text: `runner ${agent.runnerState}` })
        : null,
    );
    const usage = el('div', { className: 'agent-usage' }, usageLine(byAgent.get(agent.name)));
    usageRows.set(agent.name, usage);
    item.append(usage);
    item.addEventListener('click', open);
    item.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') open();
    });
    return item;
  }

  return {
    setUsage(next) {
      byAgent = new Map(Object.entries(next?.agents ?? {}));
      replaceChildren(project,
        el('strong', { text: 'Project usage · Today (UTC)' }),
        next ? el('span', { className: 'usage-time', text: 'As of ' + utc(next.asOf) }) : null,
        usageLine(next?.project, true),
      );
      for (const [name, node] of usageRows) replaceChildren(node, usageLine(byAgent.get(name)));
    },
    setView(view, openQuestions) {
      usageRows.clear();
      const counts = questionCounts(openQuestions);
      const agents = [...view.agents].sort((a, b) => a.name.localeCompare(b.name));
      replaceChildren(list, agents.map((agent) => row(agent, counts)));
      empty.hidden = agents.length > 0;
    },
  };
}
