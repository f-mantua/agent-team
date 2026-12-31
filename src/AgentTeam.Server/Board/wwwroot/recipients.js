// Recipients of a human message (T-40): a dropdown of check boxes filled from the board view, never typed names.
// Choices: @all, each @team, each agent as name@team with its role and state. A chosen @all covers everything else and a
// chosen @team covers its members: what is covered is disabled and not sent twice.
// The view is refreshed every few seconds, so rows are updated in place: the checked boxes and the focus stay.

import { el, escapeText } from './dom.js';

const ALL = '@all';

export function createRecipients(root) {
  const summary = root.querySelector('summary');
  const list = root.querySelector('.recipient-list');
  /** address → { choice, row, box, label, meta, state } in the order shown. */
  let rows = new Map();

  root.addEventListener('keydown', (event) => {
    if (event.key !== 'Escape' || !root.open) return;
    root.open = false;
    summary.focus();
  });

  function choicesOf(view) {
    const count = (n) => (n === 1 ? '1 agent' : `${n} agents`);
    const teams = [...view.teams].sort((a, b) => a.name.localeCompare(b.name));
    const agents = [...view.agents].sort((a, b) => a.address.localeCompare(b.address));
    return [
      { address: ALL, meta: `everyone, ${count(agents.length)}`, empty: agents.length === 0 },
      ...teams.map((team) => {
        const members = agents.filter((agent) => agent.team === team.name).length;
        return { address: `@${team.name}`, meta: `team, ${count(members)}`, empty: members === 0 };
      }),
      ...agents.map((agent) => ({ address: agent.address, meta: agent.role, state: agent.status, team: `@${agent.team}` })),
    ];
  }

  function createRow(address) {
    const box = el('input', { testid: `to-${address}`, attrs: { type: 'checkbox', name: 'to', value: address } });
    const meta = el('span', { className: 'recipient-meta' });
    const state = el('span');
    const row = el('label', { className: 'recipient' }, box, el('span', { className: 'recipient-name', text: escapeText(address) }), meta, state);
    return { row, box, meta, state };
  }

  const checked = (address) => rows.get(address)?.box.checked ?? false;
  const covered = ({ choice }) => choice.address !== ALL && (checked(ALL) || (choice.team !== undefined && checked(choice.team)));

  /** The addresses the message goes to. */
  const selected = () => [...rows.values()].filter((item) => item.box.checked && !covered(item)).map((item) => item.choice.address);

  /** Brings the disabled boxes and the summary in line with what is checked. */
  function sync() {
    for (const item of rows.values()) item.box.disabled = item.choice.empty || covered(item);
    const to = selected();
    summary.textContent = to.length ? `Recipients: ${to.join(', ')}` : 'Choose recipients';
  }

  return {
    selected,
    sync,
    selectOnly(address) {
      if (!rows.has(address)) return false;
      for (const [key, { box }] of rows) box.checked = key === address;
      root.open = false;
      sync();
      return true;
    },
    open() {
      root.open = true;
      list.querySelector('input:not(:disabled)')?.focus();
    },
    clear() {
      rows = new Map();
      list.replaceChildren();
      root.open = false;
      sync();
    },
    setView(view) {
      const next = new Map();
      for (const choice of choicesOf(view)) {
        const item = rows.get(choice.address) ?? createRow(choice.address);
        item.choice = choice;
        item.meta.textContent = escapeText(choice.meta);
        item.state.className = choice.state ? `badge status-${choice.state}` : '';
        item.state.textContent = choice.state ?? '';
        if (choice.empty) item.box.checked = false;
        next.set(choice.address, item);
      }
      for (const [address, item] of rows) if (!next.has(address)) item.row.remove();
      rows = next;
      // Only new rows are inserted: moving one that is there would take the focus from it.
      let at = list.firstElementChild;
      for (const { row } of rows.values()) {
        if (row === at) at = at.nextElementSibling;
        else list.insertBefore(row, at);
      }
      sync();
    },
  };
}
