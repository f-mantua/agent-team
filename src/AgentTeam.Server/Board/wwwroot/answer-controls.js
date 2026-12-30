import { el } from './dom.js';

export function answerControls(permission, send, choose) {
  function button(id, label, action, primary = false) {
    const node = el('button', { className: primary ? 'button primary' : 'button',
      testid: 'q-' + id, text: label, attrs: { type: 'button' } });
    node.addEventListener('click', action);
    return node;
  }

  const prefix = permission ? '' : 'quick-';
  const yes = button(prefix + 'yes', 'Yes', () => choose('yes'), permission);
  const no = button(prefix + 'no', 'No', () => choose('no'));
  if (permission) return [yes, no];

  const input = el('input', { className: 'q-input', testid: 'q-input',
    attrs: { type: 'text', 'aria-label': 'Your answer', placeholder: 'Or write an answer', autocomplete: 'off' } });
  const submit = button('send', 'Send', () => send(input.value), true);
  input.addEventListener('keydown', event => {
    if (event.key === 'Enter' && !event.isComposing) {
      event.preventDefault();
      send(input.value);
    }
  });
  const group = el('div', { className: 'q-shortcuts' }, yes, no);
  input.addEventListener('input', () => protectDraft(group, input));
  return [group, input, submit];
}

function protectDraft(group, input) {
  for (const button of group.children) button.disabled = input.disabled || input.value.length > 0;
}

export function setAnswerBusy(controls, busy) {
  for (const control of controls.querySelectorAll('button, input')) control.disabled = busy;
  const group = controls.querySelector('.q-shortcuts');
  if (group) protectDraft(group, controls.querySelector('input'));
}
