import { AnswerUnauthorizedError } from './api.js';
import { el, escapeText, focusRow } from './dom.js';
import { nameOf } from './feed.js';

// The same answers arrive in snapshots, SSE and the block response. Keep each decision
// immutable, with a separate outcome when the approval or escalation finally closes.
function record(feed, p) {
  const lead = p.answers[0];
  if (!lead || nameOf(lead.by) === 'human') return;
  const action = escapeText(p.request);
  const reason = escapeText(lead.reason);
  const entry = {
    type: 'permission', to: [p.agent], thread: 'perm-' + nameOf(p.agent),
    id: 'lead-' + p.id, createdAt: lead.at, from: lead.by,
  };
  const verdict = { approve: 'approved', deny: 'denied', escalate: 'passed to the human' }[lead.verdict];
  feed.decision({ ...entry, body: `Lead ${verdict} · ${reason}\n${action}` });
  if (p.closedAt && lead.verdict !== 'deny') {
    const blockReason = p.state === 'blocked' && p.answers[1]?.reason;
    const outcome = blockReason ? `blocked · Human reason: ${escapeText(blockReason)}` : p.state;
    feed.decision({
      ...entry, id: 'outcome-' + p.id, createdAt: p.closedAt,
      from: p.answers[1]?.by ?? 'server',
      body: `${outcome} · ${lead.by} ${verdict} · ${reason}\n${action}`,
    });
  }
}

export function createPermissions(root, api, guarded, feed, onUnauthorized, onSnapshot) {
  const list = root.querySelector('.question-rows');
  const notice = root.querySelector('output');
  const windows = new Map();
  const closed = new Set();
  let generation = 0;
  let revision = 0;
  let noticeTimer;
  let serverOffset;

  function setNotice(text, temporary = false) {
    clearTimeout(noticeTimer);
    notice.textContent = text;
    if (temporary) noticeTimer = setTimeout(() => {
      notice.textContent = '';
      tick();
    }, 5000);
  }

  function tick() {
    const now = serverOffset === undefined ? Date.now() : performance.now() + serverOffset;
    for (const row of windows.values()) {
      const seconds = Math.ceil((row.until - now) / 1000);
      // A fast browser clock must never close a window the server still accepts.
      row.left = seconds > 0 ? seconds + 's left' : null;
      row.time.textContent = row.left ?? 'ending';
    }
    root.hidden = !windows.size && !notice.textContent;
  }
  setInterval(tick, 500);

  // Guard positions, including a vacated last slot that another approval could take.
  // Appending below unchanged rows leaves their Block buttons immediately usable.
  const guardedUntil = [];
  const position = node => Array.from(list.children).indexOf(node);

  function guardFrom(node) {
    const until = performance.now() + 1000;
    for (let i = position(node); i < list.children.length; i++) guardedUntil[i] = until;
  }

  function remove(id) {
    const row = windows.get(id);
    if (!row) return;
    guardFrom(row.node);
    row.node.remove();
    windows.delete(id);
  }

  async function block(p, button) {
    const row = windows.get(p.id);
    if (!row) return;
    if (performance.now() < guardedUntil[position(row.node)]) {
      setNotice('Approvals moved. Check the action and try again.', true);
      return;
    }
    const mine = generation;
    setNotice('');
    button.disabled = true;
    try {
      const result = await api.block(p.id);
      if (mine !== generation) return;
      changed(result);
      setNotice('Blocked the action for ' + p.agent + '.', true);
    } catch (error) {
      if (mine !== generation) return;
      if (error instanceof AnswerUnauthorizedError) {
        onUnauthorized();
        setNotice('Answer access expired or revoked.');
      } else {
        const final = error.status === 409 || error.status === 404;
        setNotice(error.message || 'Block failed. Try again.', final);
        if (final) {
          closed.add(p.id);
          remove(p.id);
        } else button.disabled = false;
      }
    }
    tick();
  }

  function show(p) {
    if (closed.has(p.id) || windows.has(p.id)) return;
    const time = el('strong', { className: 'q-expiry urgent' });
    const button = el('button', { className: 'button', text: 'Block', attrs: { type: 'button' } });
    button.addEventListener('click', () => block(p, button));
    const lead = p.answers[0];
    const node = el('article', { className: 'question', testid: 'undo-' + p.id },
      el('div', { className: 'q-head' }, el('strong', { text: p.agent }), escapeText(p.tool), time),
      el('code', { className: 'q-command', text: escapeText(p.request) }),
      el('div', { className: 'q-controls' },
        el('span', { text: lead.by + ' approved · ' + escapeText(lead.reason) }),
        api.answerToken ? button : 'Blocking requires answer access.'));
    const until = Date.parse(p.undoUntil);
    windows.set(p.id, { node, time, until, permission: p });
    node.dataset.until = String(until);
    const later = Array.from(list.children).find(child => Number(child.dataset.until) > until);
    list.insertBefore(node, later ?? null);
    if (later) guardFrom(node);
  }

  function changed(p) {
    revision++;
    record(feed, p);
    if (p.state === 'undo') show(p);
    else {
      closed.add(p.id);
      remove(p.id);
    }
    tick();
  }
  document.addEventListener('board:event', ({ detail }) => {
    if (detail.kind === 'permission.changed') changed(detail.data);
  });

  async function refresh() {
    const mine = ++revision;
    const open = await guarded(() => api.get('/permissions?open=true&limit=200'));
    if (mine !== revision) return;
    if (!open) return onSnapshot(false);
    const pending = open.filter(p => p.state === 'undo');
    for (const id of windows.keys()) {
      if (!pending.some(p => p.id === id)) remove(id);
    }
    // Build the initial snapshot in display order so it does not simulate a shift.
    pending.sort((a, b) => Date.parse(a.undoUntil) - Date.parse(b.undoUntil));
    for (const p of pending) {
      show(p);
      record(feed, p);
    }
    tick();
    onSnapshot(true);
  }

  return {
    approvals() {
      return [...windows.values()].filter(row => row.left)
        .sort((a, b) => a.until - b.until)
        .map(({ permission, left, node }) => ({ permission, left, focus: () => focusRow(node) }));
    },
    // Estimate server time at the request midpoint, then count elapsed time independently of the device clock.
    syncClock(generatedAt, midpoint) {
      const serverTime = Date.parse(generatedAt);
      if (Number.isFinite(serverTime)) serverOffset = serverTime - midpoint;
    },
    refresh,
    async start() {
      refresh();
      const mine = generation;
      const history = await guarded(() => api.get('/permissions?open=false&limit=200'));
      if (mine === generation && history) history.forEach(p => record(feed, p));
    },
    disable() {
      for (const button of root.querySelectorAll('button')) button.replaceWith('Blocking requires answer access.');
    },
    reset() {
      generation++;
      revision++;
      serverOffset = undefined;
      guardedUntil.length = 0;
      closed.clear();
      windows.clear();
      list.replaceChildren();
      setNotice('');
      tick();
    },
  };
}
