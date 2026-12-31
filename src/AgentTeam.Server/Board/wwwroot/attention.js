import { createAttentionCount } from './attention-count.js';
import { age, el, escapeText, reconcileRows } from './dom.js';
import { nameOf } from './feed.js';
import { timeIsUp, timeLeft } from './questions.js';
import { EVERY_MS } from './refresh.js';

function heading(item, now) {
  const who = escapeText(nameOf(item.question.from));
  if (item.kind !== 'permission') return `Question · ${who} · ${age(item.question.createdAt, now)} ago`;
  const left = item.expiresAt ? timeLeft(item.expiresAt, now) + ' left' : 'No deadline';
  return `Permission · ${who} · ${left}`;
}

// A request keeps an agent waiting, so it wins a tie with an optional approval.
function compare(a, b) {
  if (a.kind === 'question' && b.kind === 'question') return a.created - b.created;
  if (a.kind === 'question') return 1;
  if (b.kind === 'question') return -1;
  return a.deadline - b.deadline || Number(a.kind === 'optional') - Number(b.kind === 'optional');
}

// Only navigation lives here. The original controls enforce the capabilities of the current link.
function entries(data, questions, blocked, now) {
  const result = data.approvals().map(({ permission: p, left, focus }) => ({
    id: p.id, kind: 'optional', deadline: Date.parse(p.undoUntil), open: focus,
    title: `Optional · ${escapeText(p.agent)} · ${left}`,
    text: p.request,
    note: `Approved by ${nameOf(p.answers[0].by)} · ${data.canAnswer() ? 'You can still block it' : 'Blocking requires answer access'}`,
  }));
  for (const item of questions) {
    const { id, body, createdAt } = item.question;
    result.push({
      id, kind: item.kind === 'permission' ? 'permission' : 'question',
      created: Date.parse(createdAt), deadline: item.expiresAt ? Date.parse(item.expiresAt) : Infinity,
      title: heading(item, now), text: body, open: () => data.openQuestion(id),
    });
  }
  result.sort(compare);
  for (const task of blocked) {
    result.push({
      id: task.id, kind: 'blocked', title: `Blocked · ${task.number}`, text: task.title,
      note: task.blockedReason || 'No reason given', open: () => data.openTask(task.number),
    });
  }
  return result;
}

function createRow(entry) {
  const title = el('span', { className: 'attention-label' });
  const body = el('strong');
  const note = el('span', { className: 'muted' });
  const button = el('button', { testid: 'attention-' + entry.id, attrs: { type: 'button' } },
    el('span', { className: 'attention-copy' }, title, body, note),
    el('span', { text: '→', attrs: { 'aria-hidden': 'true' } }));
  const row = {
    li: el('li', {}, button),
    update(item) {
      button.onclick = item.open;
      button.dataset.kind = item.kind;
      if (title.textContent !== item.title) title.textContent = item.title;
      const text = escapeText(item.text);
      if (body.textContent !== text) body.textContent = text;
      note.hidden = !item.note;
      const reason = escapeText(item.note ?? '');
      if (note.textContent !== reason) note.textContent = reason;
    },
  };
  row.update(entry);
  return row;
}

export function createAttention(root, data) {
  const updateCount = createAttentionCount();
  const list = el('ol', { className: 'attention-list' });
  const warning = el('p', { className: 'banner', testid: 'attention-stale', attrs: { role: 'status' } });
  const empty = el('p', { className: 'empty', testid: 'attention-empty', text: 'Nothing is waiting.' });
  root.append(el('h2', { text: 'Needs attention' }), warning, list, empty);
  const rows = new Map();
  const snapshots = new Map();
  let started;
  let overdueSince;

  // A timer wake-up may be a minute late. Give the scheduled refresh a chance
  // to finish before clearing a live count. Explicit failures always win.
  function countAvailable(now) {
    const tasks = snapshots.get('tasks');
    const questions = snapshots.get('questions');
    if (data.disconnected() || !Number.isFinite(tasks) || !Number.isFinite(questions)) return false;
    if (document.hidden || Math.min(tasks, questions) >= now - 2 * EVERY_MS) {
      overdueSince = undefined;
      return true;
    }
    overdueSince ??= now;
    return now - overdueSince < EVERY_MS;
  }

  function render() {
    const now = Date.now();
    const questions = data.questions().filter(item => !timeIsUp(item, now));
    const blocked = data.tasks().filter(task => task.status === 'blocked');
    // Optional approvals do not hold an agent up. Only required items contribute to the badge.
    const tick = performance.now();
    updateCount(data.project(), countAvailable(tick) ? questions.length + blocked.length : 0);
    if (root.hidden) return;
    const result = entries(data, questions, blocked, now);
    const overdue = tick - 2 * EVERY_MS;
    const stale = [...snapshots.values()].some(t => t < overdue) || (snapshots.size < 3 && started < overdue);
    const message = stale || data.disconnected() ? 'Updates interrupted. This list may be out of date.'
      : snapshots.size < 3 ? 'Checking for updates…' : '';
    if (warning.textContent !== message) warning.textContent = message;
    warning.hidden = !message;
    empty.hidden = Boolean(result.length || message);
    reconcileRows(list, rows, result, item => item.id, createRow, (row, item) => row.update(item));
  }

  // One clock for the lifetime of the board, independent of how often the project changes.
  setInterval(() => {
    if (!root.hidden) render();
    else if (!countAvailable(performance.now())) updateCount(data.project(), 0);
  }, 1000);
  return {
    render,
    snapshot(source, ok) {
      snapshots.set(source, ok ? performance.now() : -Infinity);
      render();
    },
    reset() {
      overdueSince = undefined;
      started = performance.now();
      snapshots.clear();
      rows.clear();
      list.replaceChildren();
      updateCount(null, 0);
    },
  };
}
