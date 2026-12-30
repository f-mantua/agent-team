// Questions: the list of open questions to the human with their controls (specs/007-board-v2/contracts/board-ui.md
// "Questions view"), used by the Questions view and by the agent view. A permission is answered with Yes/No, a question
// with text; without an answer token the row shows the terminal command instead. Rows are kept between refreshes (what
// was typed stays) and are added, updated and removed by question id. Text only via textContent (R8); hostile characters
// are shown as escapes.

import { AnswerUnauthorizedError } from './api.js';
import { age, avatar, el, escapeText, replaceChildren } from './dom.js';
import { nameOf } from './feed.js';

const URGENT_SECONDS = 120;

export const READ_ONLY_TEXT =
  'This link cannot answer questions. Run `team board --web --answer` for a link that can, or answer in a terminal with the command shown on each question.';
export const EXPIRED_LINK_TEXT =
  'Answers are off: answer link expired or revoked: run `team board --web --answer` to get a new one. The commands below still work.';

/** A permission whose `expiresAt` has passed: it can no longer be answered and is not shown or counted. */
export const timeIsUp = (item, now = Date.now()) => item.kind === 'permission' && Boolean(item.expiresAt) && Date.parse(item.expiresAt) <= now;

/** Time left until `iso`: "45s", "1m 29s", "20m", "2h 5m"; "expired" when it has passed. */
export function timeLeft(iso, now = Date.now()) {
  const seconds = Math.floor((Date.parse(iso) - now) / 1000);
  if (seconds <= 0) return 'expired';
  if (seconds < 60) return `${seconds}s`;
  if (seconds < 600) return `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m`;
  return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}m`;
}

/**
 * Copies the text of `node`: the clipboard api when the browser lets the page (it may wait for a permission that
 * never comes, so not for long), else the selection and the copy command. True when one of them worked; the text
 * stays selected either way.
 */
export async function copyText(node) {
  const range = document.createRange();
  range.selectNodeContents(node);
  const selection = window.getSelection();
  selection.removeAllRanges();
  selection.addRange(range);
  try {
    await Promise.race([
      navigator.clipboard.writeText(node.textContent),
      new Promise((_, reject) => setTimeout(() => reject(new Error('clipboard timeout')), 1000)),
    ]);
    return true;
  } catch {
    return document.execCommand('copy');
  }
}

/** The text of an answer failure, as the row shows it. */
export function failureText(error) {
  if (error instanceof AnswerUnauthorizedError) return 'Answer link expired or revoked: run `team board --web --answer`.';
  if (error?.code === 'already_answered') {
    // `details` is the whole error body; the server puts who answered under its own `details`.
    const by = error.details?.details?.answeredBy ?? error.details?.answeredBy;
    return by ? `Already answered by ${escapeText(by)}.` : 'Already answered.';
  }
  if (error?.code === 'question_expired') return 'This question has expired.';
  return `Could not send the answer: ${escapeText(error?.message ?? 'no connection')}`;
}

/**
 * `deps.answer(id, text)` returns false if the project changed during submission; `deps.onAnswered(id)` runs after a successful one (the list drops the row at
 * once); `deps.onUnauthorized()` when the answer link is refused; `deps.onStale()` when the question was closed under
 * us (the caller refreshes the list); `deps.onExpired(ids)` when permissions ran out of time on this page (the caller drops
 * them from its own list and counts).
 */
export function createQuestionList(deps) {
  const list = el('ul', { className: 'question-rows', testid: 'questions-list' });
  const rows = new Map();
  let canAnswer = false;

  function buildRow(item) {
    const q = item.question;
    const error = el('p', { className: 'error', testid: 'q-error', hidden: true });
    const controls = el('div', { className: 'q-controls' });
    const expiry = item.kind === 'permission' && item.expiresAt ? el('span', { className: 'q-expiry', testid: 'q-expiry' }) : null;
    const ageNode = el('span', { className: 'q-age', testid: 'q-age', title: 'asked' });
    const li = el(
      'li',
      { className: 'question', testid: `question-${q.id}` },
      el(
        'div',
        { className: 'q-head' },
        avatar(escapeText(nameOf(q.from))),
        el('span', { className: 'q-asker', testid: 'q-asker', text: escapeText(nameOf(q.from)), title: q.from }),
        ageNode,
        expiry,
        el('span', { className: 'q-thread', testid: 'q-thread', text: escapeText(q.thread), title: 'thread' }),
      ),
      el('p', { className: 'q-text', testid: 'q-text', text: escapeText(q.body) }),
      controls,
      error,
    );
    const row = { li, item, controls, error, expiry, ageNode, sending: false };

    function showError(text) {
      error.textContent = text ?? '';
      error.hidden = !text;
    }

    function setBusy(busy) {
      row.sending = busy;
      for (const control of controls.querySelectorAll('button, input')) {
        if (!control.matches('[data-keep]')) control.disabled = busy;
      }
    }

    async function send(text) {
      if (row.sending) return;
      if (text.trim() === '') {
        showError('Write an answer first.');
        return;
      }
      showError('');
      setBusy(true);
      try {
        if (!await deps.answer(q.id, text.trim())) return;
      } catch (failure) {
        showError(failureText(failure));
        if (failure instanceof AnswerUnauthorizedError) {
          deps.onUnauthorized();
        } else {
          if (failure?.code === 'already_answered' || failure?.code === 'question_expired') deps.onStale();
        }
        return;
      } finally {
        setBusy(false);
      }
      deps.onAnswered(q.id);
    }

    /** One command and its own Copy button; `suffix` ('yes' | 'no') is part of the test ids of a permission's two commands. */
    function commandControl(text, suffix) {
      const tail = suffix ? `-${suffix}` : '';
      const label = suffix ? `Copy ${suffix}` : 'Copy';
      const copy = el('button', { className: 'button', testid: `q-copy${tail}`, text: label, attrs: { type: 'button' } });
      const command = el('code', { className: 'q-command mono', testid: `q-command${tail}`, text });
      copy.addEventListener('click', async () => {
        copy.textContent = (await copyText(command)) ? 'Copied' : 'Select the command and copy it';
        setTimeout(() => {
          copy.textContent = label;
        }, 2000);
      });
      return [command, copy];
    }

    /**
     * Never one command for both answers ("yes|no" is a pipeline in a POSIX shell: `yes` would run and grant the permission
     * by accident): a permission shows `team answer <id> yes` and `team answer <id> no`, each copied on its own.
     */
    function commandControls() {
      if (row.item.kind === 'permission') {
        return [...commandControl(`team answer ${q.id} yes`, 'yes'), ...commandControl(`team answer ${q.id} no`, 'no')];
      }
      return commandControl(`team answer ${q.id} "<your answer>"`);
    }

    function answerControls() {
      if (item.kind === 'permission') {
        const yes = el('button', { className: 'button primary', testid: 'q-yes', text: 'Yes', attrs: { type: 'button' } });
        const no = el('button', { className: 'button', testid: 'q-no', text: 'No', attrs: { type: 'button' } });
        yes.addEventListener('click', () => send('yes'));
        no.addEventListener('click', () => send('no'));
        return [yes, no];
      }
      const input = el('input', { className: 'q-input', testid: 'q-input', attrs: { type: 'text', 'aria-label': 'Your answer', autocomplete: 'off' } });
      const sendButton = el('button', { className: 'button primary', testid: 'q-send', text: 'Send', attrs: { type: 'button' } });
      sendButton.addEventListener('click', () => send(input.value));
      input.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') {
          event.preventDefault();
          send(input.value);
        }
      });
      return [input, sendButton];
    }

    /** Answer controls with an answer token, the terminal command without (also for a link found expired). */
    row.renderControls = () => {
      replaceChildren(controls, canAnswer ? answerControls() : commandControls());
      if (row.sending) setBusy(true);
    };
    row.tick = (now) => {
      ageNode.textContent = age(row.item.question.createdAt, now);
      if (expiry) {
        const left = Math.floor((Date.parse(row.item.expiresAt) - now) / 1000);
        expiry.textContent = timeLeft(row.item.expiresAt, now);
        expiry.classList.toggle('urgent', left < URGENT_SECONDS);
      }
    };
    row.tick(Date.now());
    row.renderControls();
    return row;
  }

  setInterval(() => {
    const now = Date.now();
    const ended = [];
    for (const [id, row] of rows) {
      if (timeIsUp(row.item, now)) ended.push(id);
      else row.tick(now);
    }
    // FR-002: a permission whose time is up ends here at once (the server's list and `question.closed` come later, 5-10 s).
    for (const id of ended) {
      rows.get(id)?.li.remove();
      rows.delete(id);
    }
    if (ended.length > 0) deps.onExpired?.(ended);
  }, 1000);

  return {
    element: list,
    get count() {
      return rows.size;
    },
    /** Shows `questions` (OpenQuestionDto[], oldest first); `answerable`: an answer token is available. */
    setQuestions(questions, answerable) {
      const accessChanged = canAnswer !== answerable;
      canAnswer = answerable;
      const keep = new Set(questions.map((item) => item.question.id));
      for (const [id, row] of rows) {
        if (!keep.has(id)) {
          row.li.remove();
          rows.delete(id);
        }
      }
      const now = Date.now();
      let next = list.firstElementChild;
      for (const item of questions) {
        if (timeIsUp(item, now)) continue; // a refresh that still lists a permission past its time does not bring it back
        let row = rows.get(item.question.id);
        if (!row) {
          row = buildRow(item);
          rows.set(item.question.id, row);
        } else {
          row.item = item;
          if (accessChanged) row.renderControls();
        }
        // Reattaching even the same node blurs its input. Leave rows in server order in place.
        if (row.li !== next) list.insertBefore(row.li, next);
        next = row.li.nextElementSibling;
      }
    },
    /** Drops a row at once (after our own answer; the next refresh would too). */
    remove(id) {
      rows.get(id)?.li.remove();
      rows.delete(id);
    },
  };
}

/** The Questions view: banner, list, empty text. */
export function createQuestionsView(root, deps) {
  const banner = el('p', { className: 'banner readonly', testid: 'questions-readonly', hidden: true });
  const questions = createQuestionList(deps);
  const empty = el('p', { className: 'empty', testid: 'questions-empty', text: 'No open questions' });
  replaceChildren(root, el('h2', { text: 'Questions' }), banner, questions.element, empty);

  return {
    list: questions,
    /** `mode`: 'answer' | 'readonly' | 'expired' (the link was refused while this page was open). */
    setQuestions(items, mode) {
      questions.setQuestions(items, mode === 'answer');
      banner.textContent = mode === 'expired' ? EXPIRED_LINK_TEXT : READ_ONLY_TEXT;
      banner.hidden = mode === 'answer';
      empty.hidden = items.length > 0;
    },
  };
}
