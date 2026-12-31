// Agent view (specs/007-board-v2/contracts/board-ui.md "Agent view"): header (role, CLI, status, current task, reserved
// files), the agent's open questions (answerable like in the Questions view), the last runner turns, the live runner log,
// recent messages and the commands to follow the agent from a terminal.
//
// The log comes from the server (research.md R7/R8): `GET /agents/{name}/runner-log` once on entering, then `runner.log`
// / `runner.turn` events from a stream opened with `include=runner&agent=<name>` while the view is open; a reconnect
// asks for what was missed (`after=<last seq>`). The view scrolls with new lines unless the user scrolled up. A server
// without the endpoint (404) or an agent without a runner shows "No runner log". Text only via textContent (R8); control
// and bidirectional characters are shown as `\uXXXX`, every line is one line, cut at 2000 characters.

import { avatar, el, escapeText, replaceChildren, shortTime } from './dom.js';
import { messageRow } from './feed.js';
import { copyText, createQuestionList } from './questions.js';

const LOG_FIRST_PAGE = 500;
const LOG_KEEP = 2000;
const LINE_MAX = 2000;
const MESSAGES = 20;
const AT_BOTTOM_PX = 8;

/** "2m 5s", "45s", "1h 2m" for a duration in milliseconds. */
export function duration(ms) {
  const seconds = Math.max(0, Math.round(ms / 1000));
  if (seconds < 60) return `${seconds}s`;
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}m`;
}

/** One line of the log as shown: escaped, on one line, cut with an ellipsis. */
export function logLineText(text) {
  const one = escapeText(String(text).replace(/[\r\n]+/g, ' '));
  return one.length > LINE_MAX ? `${one.slice(0, LINE_MAX)}…` : one;
}

/**
 * `deps`: api (board api), guarded(call), questions (deps of createQuestionList), onBack(), onCompose(address), openStream(agent, onLive) →
 * { close() }: the runner stream of that agent; its `runner.*` events reach this view through `board:event` like every
 * other event, `onLive` runs each time the stream is (re)connected.
 */
export function createAgentView(root, deps) {
  const back = el('button', { className: 'link', testid: 'av-back', text: '← Agents', attrs: { type: 'button' } });
  back.addEventListener('click', deps.onBack);
  const compose = el('button', { className: 'button primary', testid: 'av-compose', text: 'Message agent', attrs: { type: 'button' } });
  const header = el('header', { className: 'av-header', testid: 'av-header' });

  const questions = createQuestionList(deps.questions);
  const noQuestions = el('p', { className: 'empty', testid: 'av-questions-empty', text: 'No open questions from this agent.' });
  const questionsSection = el('section', { className: 'av-section', testid: 'av-questions' }, el('h3', { className: 'section-title', text: 'Open questions' }), questions.element, noQuestions);

  const turnsList = el('ul', { className: 'av-turn-rows', testid: 'av-turn-rows' });
  const noTurns = el('p', { className: 'empty', text: 'No turns reported yet.' });
  const turnsSection = el('section', { className: 'av-section', testid: 'av-turns' }, el('h3', { className: 'section-title', text: 'Last turns' }), turnsList, noTurns);

  const log = el('div', { className: 'av-log-lines', testid: 'av-log-lines', attrs: { role: 'log', 'aria-live': 'off', tabindex: '0' } });
  const none = el('p', { className: 'empty', testid: 'av-log-none', text: 'No runner log for this agent (not started by a runner)', hidden: true });
  const latest = el('button', { className: 'button', testid: 'av-log-latest', text: 'Jump to latest', hidden: true, attrs: { type: 'button' } });
  const logSection = el('section', { className: 'av-section av-log', testid: 'av-log' }, el('h3', { className: 'section-title', text: 'Runner log' }), none, log, latest);

  const messagesList = el('ol', { className: 'messages', testid: 'av-message-rows' });
  const noMessages = el('p', { className: 'empty', text: 'No messages from or to this agent yet.' });
  const messagesSection = el('section', { className: 'av-section av-messages', testid: 'av-messages' }, el('h3', { className: 'section-title', text: 'Recent messages' }), messagesList, noMessages);

  const commandsSection = el('section', { className: 'av-section', testid: 'av-commands' }, el('h3', { className: 'section-title', text: 'From a terminal' }));

  // Keep the actions outside the refreshed header so a live update cannot steal keyboard focus.
  const actions = el('div', { className: 'av-header' }, back, compose);
  replaceChildren(root, actions, header, questionsSection, turnsSection, logSection, messagesSection, commandsSection);

  // ---------- state of the agent being shown ----------
  let name = null;
  let generation = 0;
  let stream = null;
  let lastSeq = 0;
  let wasLive = false;
  const turns = new Map(); // turn number (+ runner life) → turn
  const shownMessages = new Set();

  function atBottom() {
    return log.scrollHeight - log.scrollTop - log.clientHeight <= AT_BOTTOM_PX;
  }

  function scrollToLatest() {
    log.scrollTop = log.scrollHeight;
    latest.hidden = true;
  }

  log.addEventListener('scroll', () => {
    if (atBottom()) latest.hidden = true;
  });
  latest.addEventListener('click', scrollToLatest);

  function addLines(lines) {
    const fresh = lines.filter((l) => l.seq > lastSeq).sort((a, b) => a.seq - b.seq);
    if (fresh.length === 0) return;
    const follow = atBottom();
    for (const line of fresh) {
      lastSeq = line.seq;
      const row = el(
        'div',
        { className: line.kind === 'gap' ? 'log-line gap' : 'log-line', testid: line.kind === 'gap' ? 'av-log-gap' : 'av-log-line', dataset: { seq: String(line.seq), kind: line.kind } },
        el('time', { className: 'log-time', text: shortTime(line.at), attrs: { datetime: line.at } }),
        line.turn === null || line.turn === undefined ? null : el('span', { className: 'log-turn', text: `#${line.turn}` }),
        el('span', { className: 'log-text', text: logLineText(line.text) }),
      );
      log.append(row);
    }
    while (log.childElementCount > LOG_KEEP) log.firstElementChild.remove();
    none.hidden = true;
    if (follow) scrollToLatest();
    else latest.hidden = false;
  }

  function turnBadge(turn) {
    if (!turn.endedAt) return el('span', { className: 'badge turn-outcome running', text: 'running' });
    const failed = turn.outcome === 'failed' || turn.outcome === 'auth_failed';
    return el('span', {
      className: failed ? 'badge turn-outcome failed' : 'badge turn-outcome',
      text: escapeText(turn.outcome ?? 'ended'),
    });
  }

  function renderTurns() {
    const rows = [...turns.values()].sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime());
    replaceChildren(
      turnsList,
      rows.slice(0, 50).map((t) =>
        el(
          'li',
          { className: 'av-turn', testid: `av-turn-${t.turn}` },
          el('span', { className: 'turn-number', text: `#${t.turn}` }),
          el('time', { className: 'turn-start', text: shortTime(t.startedAt), attrs: { datetime: t.startedAt } }),
          el('span', { className: 'turn-duration', text: t.endedAt ? duration(Date.parse(t.endedAt) - Date.parse(t.startedAt)) : 'running' }),
          turnBadge(t),
          t.costUsd === null || t.costUsd === undefined ? null : el('span', { className: 'turn-cost', text: `$${Number(t.costUsd).toFixed(2)}` }),
        ),
      ),
    );
    noTurns.hidden = rows.length > 0;
  }

  function addTurn(turn) {
    turns.set(`${turn.runnerStartedAt ?? ''}/${turn.turn}`, turn);
    renderTurns();
  }

  function addMessage(message, { front }) {
    if (shownMessages.has(message.id)) return;
    shownMessages.add(message.id);
    const row = messageRow(message);
    if (front) messagesList.prepend(row);
    else messagesList.append(row);
    while (messagesList.childElementCount > MESSAGES) messagesList.lastElementChild.remove();
    noMessages.hidden = true;
  }

  function mentions(message) {
    const recipients = message.recipients?.length ? message.recipients : message.to ?? [];
    return [message.from, ...recipients].some((address) => address.split('@')[0] === name);
  }

  function renderCommands() {
    const commands = [
      ['logs', `team logs -f ${name}`],
      ['attach', `team attach ${name}`],
      ['restart', `team restart ${name}`],
    ];
    replaceChildren(
      commandsSection,
      el('h3', { className: 'section-title', text: 'From a terminal' }),
      commands.map(([id, text]) => {
        const code = el('code', { className: 'mono', testid: `av-cmd-${id}`, text });
        const copy = el('button', { className: 'button', testid: `av-copy-${id}`, text: 'Copy', attrs: { type: 'button' } });
        copy.addEventListener('click', async () => {
          copy.textContent = (await copyText(code)) ? 'Copied' : 'Select the command and copy it';
          setTimeout(() => {
            copy.textContent = 'Copy';
          }, 2000);
        });
        return el('div', { className: 'av-command' }, code, copy);
      }),
    );
  }

  // ---------- loading ----------

  async function loadLog(after) {
    const mine = generation;
    const query = after ? `?after=${after}&limit=${LOG_FIRST_PAGE}` : `?limit=${LOG_FIRST_PAGE}`;
    const result = await deps.guarded(() => deps.api.get(`/agents/${encodeURIComponent(name)}/runner-log${query}`));
    if (mine !== generation) return;
    if (!result || !Array.isArray(result.lines)) {
      if (!after && log.childElementCount === 0) none.hidden = false; // no endpoint or no runner log
      return;
    }
    addLines(result.lines);
    none.hidden = log.childElementCount > 0 || result.hasRunner !== false;
  }

  async function loadTurns() {
    const mine = generation;
    const result = await deps.guarded(() => deps.api.get(`/agents/${encodeURIComponent(name)}/runner-turns`));
    if (mine !== generation || !result || !Array.isArray(result.turns)) return;
    for (const turn of result.turns) turns.set(`${turn.runnerStartedAt ?? ''}/${turn.turn}`, turn);
    renderTurns();
  }

  async function loadMessages() {
    const mine = generation;
    const page = await deps.guarded(() => deps.api.get(`/messages?agent=${encodeURIComponent(name)}&limit=${MESSAGES}`));
    if (mine !== generation || !Array.isArray(page)) return;
    for (const message of page) addMessage(message, { front: false });
  }

  function onEvent(event) {
    if (name === null) return;
    if (event.kind === 'message.sent' && event.message && mentions(event.message)) {
      addMessage(event.message, { front: true });
    } else if (event.kind === 'runner.log' && event.data?.agent === name && Array.isArray(event.data.lines)) {
      addLines(event.data.lines);
    } else if (event.kind === 'runner.turn' && event.data?.agent === name && event.data.turn) {
      addTurn(event.data.turn);
    }
  }
  document.addEventListener('board:event', ({ detail }) => onEvent(detail));

  function leave() {
    generation += 1;
    stream?.close();
    stream = null;
    name = null;
  }

  return {
    /** Leaves the agent being shown (the route changed, the project changed): the stream is closed. */
    leave,
    /** Shows `agent` (BoardAgentDto) with the board's open questions; loads log, turns and messages when the agent changes. */
    show(agent, openQuestions, answerable) {
      compose.hidden = !deps.api.canWrite;
      compose.onclick = () => deps.onCompose(agent.address);
      const files = agent.reservations.flatMap((r) => r.patterns);
      replaceChildren(
        header,
        avatar(agent.name),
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
      const own = openQuestions.filter((item) => item.question.from.split('@')[0] === agent.name);
      questions.setQuestions(own, answerable);
      noQuestions.hidden = own.length > 0;

      if (name === agent.name) return;
      leave();
      name = agent.name;
      const mine = generation;
      lastSeq = 0;
      wasLive = false;
      turns.clear();
      shownMessages.clear();
      log.replaceChildren();
      messagesList.replaceChildren();
      turnsList.replaceChildren();
      none.hidden = true;
      latest.hidden = true;
      noMessages.hidden = false;
      noTurns.hidden = false;
      renderCommands();
      loadLog(0);
      loadTurns();
      loadMessages();
      stream = deps.openStream(agent.name, () => {
        // Live again after a drop: ask for the lines that came while it was away.
        if (mine === generation && wasLive) loadLog(lastSeq);
        wasLive = true;
      });
    },
  };
}
