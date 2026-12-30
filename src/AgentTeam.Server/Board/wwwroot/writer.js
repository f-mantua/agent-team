import { UnauthorizedError } from './api.js';
import { createRecipients } from './recipients.js';

const maxRecipients = 50; // MessageRules.MaxRecipients counts addresses, including group addresses.

export function createWriter(api) {
  const panel = document.querySelector('#writer');
  const create = panel.querySelector('#create');
  const directive = panel.querySelector('#directive');
  const confirm = panel.querySelector('#confirm');
  const send = confirm.querySelector('#send');
  const info = panel.querySelector('output');
  const recipients = createRecipients(directive.querySelector('.recipients'));
  let draft;
  let project = null;
  let generation = 0;

  async function submit(form, path, body) {
    const current = generation;
    const fields = form.querySelector('fieldset');
    if (fields.disabled || !api.canWrite || project?.id !== api.projectId) return;
    fields.disabled = true;
    info.textContent = 'Sending…';
    try {
      await api.post(path, body);
      if (current !== generation) return;
      form.reset();
      recipients.sync();
      info.textContent = 'Sent';
      if (form === directive) cancel();
    } catch (error) {
      if (current !== generation) return;
      const warning = error instanceof UnauthorizedError
        ? 'Write access expired. Request a new link.'
        : 'Could not confirm delivery. Check the board before trying again.';
      info.textContent = warning;
      if (form === directive && draft) draft.warning = warning;
    } finally {
      if (current === generation) fields.disabled = false;
    }
  }

  create.onsubmit = (event) => {
    event.preventDefault();
    submit(create, '/tasks', { title: create.elements.title.value });
  };
  directive.onsubmit = (event) => {
    event.preventDefault();
    if (!api.canWrite || project?.id !== api.projectId) return;
    const to = recipients.selected();
    if (to.length === 0 || to.length > maxRecipients) {
      cancel();
      info.textContent = to.length === 0
        ? 'Choose at least one recipient.'
        : `Choose at most ${maxRecipients} addresses. Use @team or @all to reach more agents.`;
      recipients.open();
      return;
    }
    // Previewing the same draft after a lost response must retry with the same key.
    if (draft) return;
    info.textContent = '';
    const body = directive.elements.body.value;
    const type = directive.elements.kind.value;
    const urgent = type === 'directive';
    const priority = urgent ? 'urgent' : 'normal';
    draft = { projectId: project.id, message: { to, body, type, priority, idempotencyKey: crypto.randomUUID() } };
    const label = urgent ? 'Urgent directive' : 'Message';
    confirm.querySelector('p').textContent =
      `${label}\n${project.name} (${project.id}) → ${to.join(', ')}\n${body}`;
    send.textContent = urgent ? 'Send urgent directive' : 'Send message';
    send.classList.toggle('urgent', urgent);
    confirm.hidden = false;
  };
  function cancel() {
    confirm.hidden = true;
    draft = null;
  }
  directive.oninput = () => {
    recipients.sync();
    cancel();
  };
  confirm.querySelector('#cancel').onclick = cancel;
  send.onclick = () => {
    if (draft?.projectId === api.projectId) submit(directive, "/messages", draft.message);
  };

  /** Another project (or none yet): nothing of the previous one stays, its members included. */
  function reset(loaded = null) {
    project = loaded;
    generation++;
    panel.hidden = !api.canWrite || project?.id !== api.projectId;
    info.textContent = '';
    cancel();
    for (const form of [create, directive]) {
      form.reset();
      form.querySelector('fieldset').disabled = false;
    }
    recipients.clear();
  }

  /** The members of the loaded project; a previewed message whose recipients are not all there any more is cancelled. */
  function setView(view) {
    if (view.project.id !== project?.id) return;
    recipients.setView(view);
    if (!draft || directive.querySelector('fieldset').disabled) return;
    if (recipients.selected().join() !== draft.message.to.join()) {
      // A new preview gets a new idempotency key. Keep any warning about the previous attempt.
      info.textContent = draft.warning
        ? draft.warning + ' Recipients changed too.'
        : 'Recipients changed. Check them and preview again.';
      cancel();
    }
  }

  function compose(address) {
    if (!api.canWrite || project?.id !== api.projectId || directive.querySelector('fieldset').disabled) return;
    if (draft?.warning) {
      info.textContent = draft.warning + ' Resolve this draft before messaging another agent.';
      confirm.querySelector('#cancel').focus();
      return;
    }
    if (!recipients.selectOnly(address)) return;
    cancel();
    directive.elements.kind.value = 'info';
    info.textContent = '';
    directive.elements.body.focus();
    directive.scrollIntoView({ block: 'center' });
  }

  return { reset, setView, compose };
}
