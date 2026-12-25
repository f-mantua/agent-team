import { UnauthorizedError } from './api.js';

export function createWriter(api) {
  const panel = document.querySelector('#writer');
  const create = panel.querySelector('#create');
  const directive = panel.querySelector('#directive');
  const confirm = panel.querySelector('#confirm');
  const info = panel.querySelector('output');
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
      info.textContent = 'Sent';
      confirm.hidden = true;
      draft = null;
    } catch (error) {
      if (current === generation) info.textContent = error instanceof UnauthorizedError
        ? 'Write access expired. Request a new link.'
        : 'Could not confirm delivery. Check the board before trying again.';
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
    const to = directive.elements.to.value.split(',').map(s => s.trim()).filter(Boolean);
    const body = directive.elements.body.value;
    draft = { projectId: project.id, message: { to, body, type: 'directive', priority: 'urgent', idempotencyKey: crypto.randomUUID() } };
    confirm.querySelector('p').textContent =
      project.name + " (" + project.id + ")" + ' → ' + to.join(', ') + '\n' + body;
    confirm.hidden = false;
  };
  function cancel() {
    confirm.hidden = true;
    draft = null;
  }
  directive.oninput = cancel;
  confirm.querySelector('#cancel').onclick = cancel;
  confirm.querySelector('#send').onclick = () => {
    if (draft?.projectId === api.projectId) submit(directive, "/messages", draft.message);
  };
  return (loaded = null) => {
    project = loaded;
    generation++;
    panel.hidden = !api.canWrite || project?.id !== api.projectId;
    info.textContent = '';
    cancel();
    for (const form of [create, directive]) {
      form.reset();
      form.querySelector('fieldset').disabled = false;
    }
  };
}
