// Message feed (contracts/board-ui.md "Feed row"): newest first, filters by agent / thread / type, "load older"
// pages, live additions from `message.sent` events filtered with the same rules as the server (data-model.md
// "Feed query"). Rows are deduplicated by message id. Text only via textContent (R8).

import { avatar, el, replaceChildren, setOptions, shortTime } from './dom.js';

const PAGE_SIZE = 50;
const TYPES = ['task', 'status', 'handoff', 'bug', 'question', 'answer', 'contract', 'directive', 'ack', 'info', 'comment', 'permission'];
const COLLAPSE_LINES = 6;
const COLLAPSE_CHARS = 600;

/** Agent name of an address (`dev-1@default` → `dev-1`). */
export function nameOf(address) {
  const at = address.indexOf('@');
  return at < 0 ? address : address.slice(0, at);
}

/** Resolved recipients (addresses) of a message, or its `to` when there are none. */
export function recipientsOf(message) {
  return message.recipients?.length ? message.recipients : message.to ?? [];
}

/** One feed row (also used by the task detail's related messages). */
export function messageRow(message) {
  const lines = message.body.split('\n').length;
  const long = lines > COLLAPSE_LINES || message.body.length > COLLAPSE_CHARS;
  const body = el('p', { className: long ? 'msg-body collapsed' : 'msg-body', testid: 'feed-body', text: message.body });
  const expand = long
    ? el('button', { className: 'link', testid: 'feed-expand', text: 'more', attrs: { type: 'button' } })
    : null;
  expand?.addEventListener('click', () => {
    const collapsed = body.classList.toggle('collapsed');
    expand.textContent = collapsed ? 'more' : 'less';
  });
  return el(
    'li',
    { className: `msg type-${message.type}`, testid: `msg-${message.id}`, dataset: { id: message.id, at: message.createdAt } },
    el(
      'div',
      { className: 'msg-head' },
      el('time', {
        className: 'msg-time',
        testid: 'feed-time',
        text: shortTime(message.createdAt),
        title: new Date(message.createdAt).toLocaleString(),
        attrs: { datetime: message.createdAt },
      }),
      avatar(nameOf(message.from)),
      el('span', { className: 'msg-from', testid: 'feed-from', text: nameOf(message.from), title: message.from }),
      el('span', { className: 'arrow', text: '→', attrs: { 'aria-hidden': 'true' } }),
      el('span', {
        className: 'msg-to',
        testid: 'feed-to',
        text: recipientsOf(message).map(nameOf).join(', '),
        title: recipientsOf(message).join(', '),
      }),
      el('span', { className: `badge type-${message.type}`, testid: 'feed-type', text: message.type }),
      message.priority && message.priority !== 'normal'
        ? el('span', { className: `badge priority-${message.priority}`, testid: 'feed-priority', text: message.priority })
        : null,
      el('span', { className: 'msg-thread', testid: 'feed-thread', text: message.thread, title: 'thread' }),
    ),
    body,
    expand,
  );
}

/**
 * root: the feed section. api: the board api. guarded(call): runs an api call, handling 401/403 for the page.
 */
export function createFeed(root, api, guarded) {
  const agent = el('select', { testid: 'feed-filter-agent', attrs: { name: 'agent', 'aria-label': 'Agent' } });
  const thread = el('input', {
    testid: 'feed-filter-thread',
    attrs: { type: 'text', name: 'thread', placeholder: 'thread', 'aria-label': 'Thread', autocomplete: 'off' },
  });
  const type = el('select', { testid: 'feed-filter-type', attrs: { name: 'type', 'aria-label': 'Type' } });
  setOptions(type, [{ value: '', label: 'All types' }, ...TYPES.map((t) => ({ value: t, label: t }))]);
  setOptions(agent, [{ value: '', label: 'All agents' }]);
  const filters = el(
    'form',
    { className: 'filters' },
    el('label', {}, 'Agent ', agent),
    el('label', {}, 'Thread ', thread),
    el('label', {}, 'Type ', type),
  );
  const list = el('ol', { className: 'messages' });
  const empty = el('p', { className: 'empty', text: 'No messages yet.', hidden: true });
  const more = el('button', { className: 'more', testid: 'feed-more', text: 'Load older', hidden: true, attrs: { type: 'button' } });
  replaceChildren(root, el('h2', { text: 'Messages' }), filters, list, empty, more);

  const shown = new Set();
  const decisions = new Map();
  let oldest;
  let current = { agent: '', thread: '', type: '' };
  let generation = 0;
  let hasMore = false;
  let loading = false;

  function readFilters() {
    return { agent: agent.value, thread: thread.value.trim(), type: type.value };
  }

  function matches(message, f = current) {
    if (f.type && message.type !== f.type) return false;
    if (f.thread && message.thread !== f.thread) return false;
    if (f.agent && nameOf(message.from) !== f.agent && !recipientsOf(message).some((r) => nameOf(r) === f.agent)) {
      return false;
    }
    return true;
  }

  function query(before) {
    const params = new URLSearchParams({ limit: String(PAGE_SIZE) });
    if (current.agent) params.set('agent', current.agent);
    if (current.thread) params.set('thread', current.thread);
    if (current.type) params.set('type', current.type);
    if (before) params.set('before', before);
    return `/messages?${params}`;
  }

  function updateChrome() {
    more.hidden = !hasMore;
    empty.hidden = shown.size > 0;
  }

  // Permission answers have timestamps, but no message ULID. Keep the REST cursor separate.
  function insert(message, fromPage = false) {
    if (shown.has(message.id)) return;
    let before = null;
    for (const row of list.children) {
      if (message.type === 'permission' || row.classList.contains('type-permission')
        ? Date.parse(row.dataset.at) < Date.parse(message.createdAt)
        : row.dataset.id < message.id) {
        before = row;
        break;
      }
    }
    if (!fromPage && before === null && hasMore && message.type !== 'permission') return; // older than the loaded page: it comes with "load older"
    shown.add(message.id);
    list.insertBefore(messageRow(message), before);
  }

  async function load(before) {
    const mine = generation;
    loading = true;
    const page = current.type === 'permission' ? [] : await guarded(() => api.get(query(before)));
    loading = false;
    if (mine !== generation || page === null) return;
    if (!before) {
      shown.clear();
      list.replaceChildren();
    }
    for (const message of page) insert(message, true);
    oldest = page.at(-1)?.id;
    hasMore = page.length === PAGE_SIZE;
    for (const decision of decisions.values()) {
      if (matches(decision)) insert(decision);
    }
    updateChrome();
  }

  function applyFilters() {
    const next = readFilters();
    if (next.agent === current.agent && next.thread === current.thread && next.type === current.type) return;
    current = next;
    generation += 1;
    load(null);
  }

  filters.addEventListener('submit', (event) => {
    event.preventDefault();
    applyFilters();
  });
  filters.addEventListener('change', applyFilters);
  more.addEventListener('click', () => {
    if (loading) return;
    load(oldest);
  });

  document.addEventListener('board:event', ({ detail: event }) => {
    if (event.kind === 'message.sent' && event.message && matches(event.message)) {
      insert(event.message);
      updateChrome();
    }
  });

  return {
    decision(message) {
      if (decisions.has(message.id)) return;
      decisions.set(message.id, message);
      if (matches(message)) insert(message);
      updateChrome();
    },
    /** First page, with the current filters. */
    start: () => load(null),
    /** Another project (switcher): drops the rows and the filters; the caller then `start()`s again. */
    reset() {
      generation += 1;
      decisions.clear();
      agent.value = '';
      thread.value = '';
      type.value = '';
      current = { agent: '', thread: '', type: '' };
      shown.clear();
      list.replaceChildren();
      hasMore = false;
      updateChrome();
    },
    /** Agent names for the agent filter. */
    setAgents(names) {
      const all = [...new Set(['human', ...names])].sort();
      setOptions(agent, [{ value: '', label: 'All agents' }, ...all.map((n) => ({ value: n, label: n }))]);
    },
  };
}
