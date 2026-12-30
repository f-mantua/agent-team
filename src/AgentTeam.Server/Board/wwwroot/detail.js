// Task detail drawer (contracts/board-ui.md "Task detail"): description, assignee, dependencies, status history,
// related messages (GET messages?task=), comments and a form to comment as the human. Kept up to date from events
// while open. Text only via textContent (R8).

import { ApiError, UnauthorizedError } from './api.js';
import { el, escapeText, replaceChildren, setOptions, shortTime } from './dom.js';
import { messageRow, nameOf } from './feed.js';

/**
 * root: the drawer element (hidden when closed). api: the board api. guarded(call): runs a call, handling 401/403.
 * onUnauthorized(): the page lost its authorization. taskNumber(id): the T-n of a task id (dependencies are ids).
 */
export function createDetail(root, api, guarded, { onUnauthorized, taskNumber = (id) => id }) {
  const title = el('h2', { className: 'detail-title', testid: 'detail-title' });
  const close = el('button', { className: 'close', testid: 'detail-close', text: '×', attrs: { type: 'button', 'aria-label': 'Close' } });
  const status = el('span', { className: 'badge', testid: 'detail-status' });
  const assignee = el('dd', { testid: 'detail-assignee' });
  const team = el('dd', { testid: 'detail-team' });
  const deps = el('dd', { testid: 'detail-deps' });
  const description = el('p', { className: 'detail-description', testid: 'detail-description' });
  const history = el('ol', { className: 'history', testid: 'task-history' });
  const messages = el('ol', { className: 'messages', testid: 'task-messages' });
  const comments = el('ol', { className: 'comments', testid: 'task-comments' });
  const input = el('textarea', {
    testid: 'comment-input',
    attrs: { rows: '3', name: 'body', placeholder: 'Write a comment for the people on this task…', 'aria-label': 'Comment' },
  });
  const send = el('button', { className: 'button primary', testid: 'comment-send', text: 'Comment', attrs: { type: 'submit' } });
  const error = el('p', { className: 'error', testid: 'comment-error', hidden: true, attrs: { role: 'alert' } });
  const form = el('form', { className: 'comment-form' }, input, el('div', { className: 'form-row' }, error, send));
  form.hidden = true;
  const loadError = el('p', {
    className: 'error', testid: 'task-load-error', hidden: true, attrs: { role: 'alert' },
    text: 'Could not load this task. Retrying on the next refresh.',
  });
  const owner = el('select', { testid: 'assign-name', attrs: { 'aria-label': 'Assign to' } });
  let choosing = false;
  owner.addEventListener('change', () => { choosing = owner.value !== (task?.assignee ?? ''); });

  let agents = [];
  function syncOwner() {
    const options = [{ value: '', label: 'Choose an agent' }];
    for (const agent of [...agents].sort((a, b) => a.name.localeCompare(b.name))) {
      options.push({ value: agent.name, label: escapeText(`${agent.address} · ${agent.role} · ${agent.status}`) });
    }
    // The board snapshot omits the human and former members. Keep a former owner only on their task.
    options.push({ value: 'human', label: 'human' });
    const current = task?.assignee ?? '';
    if (current && !options.some(o => o.value === current)) {
      options.push({ value: current, label: escapeText(current) + ' · left' });
    }
    // Leave the native picker alone on unchanged snapshots, including while it is open.
    if (owner.length !== options.length || options.some((o, i) => owner.options[i].value !== o.value || owner.options[i].text !== o.label)) {
      setOptions(owner, options);
    }
    if (!owner.value || owner.value === current) choosing = false;
    if (!choosing && owner.value !== current) owner.value = current;
  }
  const assign = el('button', { className: 'button', testid: 'assign', text: 'Assign' });
  const move = el('button', { className: 'button', testid: 'move', text: 'Move' });
  const state = el('select', { testid: 'move-state', attrs: { 'aria-label': 'Move to' } });
  for (const value of ['todo', 'doing', 'review', 'done', 'blocked']) state.add(new Option(value, value));
  const reason = el('input', { attrs: { placeholder: 'Reason if blocked', 'aria-label': 'Reason if blocked' } });
  const actions = el('fieldset', { hidden: true }, owner, assign, state, reason, move);

  async function change(action, data) {
    if (!task || actions.disabled || !api.canWrite) return;
    const original = generation;
    actions.disabled = true;
    showError('');
    try {
      await api.post(path() + '/' + action, { ...data, expectedVersion: task.version });
      if (generation === original) await loadTask();
    } catch (e) {
      if (generation !== original) return;
      if (e.status === 409) {
        await loadTask();
        showError('Task changed. Review the current owner and status before trying again.');
      } else {
        showError(e instanceof UnauthorizedError ? 'Write access expired. Request a new link.'
          : e instanceof ApiError ? e.message : 'Delivery uncertain. Check the task before retrying.');
      }
    } finally { if (generation === original) actions.disabled = false; }
  }
  assign.onclick = () => {
    if (!owner.value) {
      showError('Choose an agent to assign this task.');
      owner.focus();
      return;
    }
    change('assign', { assignee: owner.value });
  };
  move.onclick = () => change('status', { status: state.value, reason: reason.value || null });

  const backdrop = el('div', { className: 'backdrop', hidden: true });
  root.before(backdrop);
  replaceChildren(
    root,
    el('header', {}, el('div', {}, title, status), close),
    el(
      'div',
      { className: 'detail-body' },
      loadError,
      el('dl', { className: 'facts' }, el('dt', { text: 'Assignee' }), assignee, el('dt', { text: 'Team' }), team,
        el('dt', { text: 'Depends on' }), deps),
      description,
      actions,
      el('h3', { className: 'section-title', text: 'History' }),
      history,
      el('h3', { className: 'section-title', text: 'Comments' }),
      comments,
      form,
      el('h3', { className: 'section-title', text: 'Related messages' }),
      messages,
    ),
  );

  let task = null; // the open task (TaskDto with history)
  let number = null;
  let generation = 0;
  let retryLoad = false;

  const path = () => `/tasks/${encodeURIComponent(number)}`;

  function showTask(t) {
    // A live update can arrive while a POST is still pending. Only the first load unlocks the fieldset.
    if (!task) actions.disabled = false;
    task = t;
    retryLoad = false;
    loadError.hidden = true;
    syncOwner();
    title.textContent = `${t.number} · ${t.title}`;
    status.textContent = t.status;
    status.className = `badge status-${t.status}`;
    assignee.textContent = t.assignee ?? 'unassigned';
    team.textContent = t.team ?? 'default';
    deps.textContent = t.dependsOn?.length ? t.dependsOn.map(taskNumber).join(', ') : '—';
    description.textContent = t.description || 'No description.';
    description.classList.toggle('none', !t.description);
    replaceChildren(
      history,
      (t.history ?? []).map((h) =>
        el(
          'li',
          { testid: 'history-entry' },
          el('span', { className: `badge status-${h.toStatus}`, testid: 'history-status', text: h.toStatus }),
          h.fromStatus ? el('span', { className: 'muted', text: `from ${h.fromStatus}` }) : el('span', { className: 'muted', text: 'created' }),
          el('span', { testid: 'history-by', text: `by ${nameOf(h.actor)}` }),
          el('time', { className: 'muted', testid: 'history-at', text: shortTime(h.at), title: new Date(h.at).toLocaleString(), attrs: { datetime: h.at } }),
          h.reason ? el('p', { className: 'history-reason', testid: 'history-reason', text: h.reason }) : null,
        ),
      ),
    );
  }

  function showComments(list) {
    replaceChildren(
      comments,
      list.length === 0
        ? [el('li', { className: 'empty', text: 'No comments yet.' })]
        : list.map((c) =>
            el(
              'li',
              { className: 'comment', testid: 'comment', dataset: { id: c.id } },
              el(
                'div',
                { className: 'msg-head' },
                el('span', { className: 'msg-from', testid: 'comment-author', text: nameOf(c.author) }),
                el('time', { text: shortTime(c.createdAt), title: new Date(c.createdAt).toLocaleString(), attrs: { datetime: c.createdAt } }),
              ),
              el('p', { className: 'msg-body', testid: 'comment-body', text: c.body }),
            ),
          ),
    );
  }

  function showMessages(list) {
    // Comment messages are already listed as comments.
    const related = list.filter((m) => m.type !== 'comment');
    replaceChildren(messages, related.length === 0 ? [el('li', { className: 'empty', text: 'No related messages.' })] : related.map(messageRow));
  }

  async function loadTask() {
    retryLoad = false;
    const mine = number;
    const opened = generation;
    const t = await guarded(() => api.get(path()));
    if (opened !== generation || mine !== number) return;
    if (t && (!task || t.version >= task.version)) showTask(t);
    else if (!t && !task) {
      loadError.hidden = false;
      retryLoad = true;
    }
  }

  async function loadComments() {
    const mine = number;
    const opened = generation;
    const list = await guarded(() => api.get(`${path()}/comments`));
    if (list && opened === generation && mine === number) showComments(list);
  }

  async function loadMessages() {
    const mine = number;
    const opened = generation;
    const list = await guarded(() => api.get(`/messages?task=${encodeURIComponent(mine)}&limit=200`));
    if (list && opened === generation && mine === number) showMessages(list);
  }

  function showError(text) {
    error.textContent = text;
    error.hidden = !text;
  }

  function hide() {
    generation++;
    number = null;
    task = null;
    root.hidden = true;
    backdrop.hidden = true;
  }

  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    if (!number || send.disabled) return;
    const body = input.value;
    const submitted = generation;
    if (!body.trim()) {
      showError('Write some text first.');
      return;
    }
    send.disabled = true;
    showError('');
    try {
      await api.post(`${path()}/comments`, { body });
      if (submitted !== generation) return;
      if (input.value === body) input.value = "";
      await loadComments();
    } catch (e) {
      if (submitted !== generation) return;
      if (e instanceof UnauthorizedError) showError("Write access expired. Request a new link.");
      else showError(e instanceof ApiError ? e.message : 'The comment could not be sent. Try again.');
    } finally {
      if (submitted === generation) send.disabled = false;
    }
  });
  input.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) form.requestSubmit();
  });
  close.addEventListener('click', hide);
  backdrop.addEventListener('click', hide);
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape' && !root.hidden) hide();
  });

  document.addEventListener('board:event', ({ detail: event }) => {
    if (!number) return;
    const data = event.data ?? {};
    if (event.kind === 'task.updated' && (event.subjectId === task?.id || data.number === number)) loadTask();
    if (event.kind === 'task.commented' && (data.number === number || data.taskId === task?.id)) loadComments();
    if (event.kind === 'message.sent' && event.message) {
      const m = event.message;
      const related =
        m.thread === `task-${number}` ||
        (m.refs ?? []).some((r) => r.kind === 'task' && (r.value === number || r.value === task?.id));
      if (related) loadMessages();
    }
  });

  return {
    setView(view) {
      agents = view.agents;
      if (!number) return;
      syncOwner();
      if (retryLoad) loadTask();
    },
    /** Opens the drawer on task `taskNumber` (e.g. "T-3"). */
    open(taskNumber) {
      generation++;
      send.disabled = false;
      actions.disabled = true;
      choosing = false;
      number = taskNumber;
      form.hidden = actions.hidden = !api.canWrite;
      owner.value = reason.value = input.value = "";
      state.value = "todo";
      task = null;
      loadError.hidden = true;
      syncOwner();
      status.textContent = assignee.textContent = team.textContent = deps.textContent = description.textContent = '';
      title.textContent = taskNumber;
      showError('');
      replaceChildren(history);
      replaceChildren(comments);
      replaceChildren(messages);
      root.hidden = false;
      backdrop.hidden = false;
      loadTask();
      loadComments();
      loadMessages();
      (api.canWrite ? input : close).focus();
    },
    close: hide,
  };
}
