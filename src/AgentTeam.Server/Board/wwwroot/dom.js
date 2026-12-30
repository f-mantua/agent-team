// Tiny DOM helpers shared by the board modules. Text is always set with textContent, never parsed as HTML (R8).

/**
 * Creates an element. `props`: className, testid, text, title, hidden, attrs ({name: value}), dataset.
 * `children`: nodes or strings (strings become text nodes); null/undefined/false are skipped.
 */
export function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  if (props.className) node.className = props.className;
  if (props.testid) node.dataset.testid = props.testid;
  if (props.text !== undefined && props.text !== null) node.textContent = String(props.text);
  if (props.title) node.title = props.title;
  if (props.hidden) node.hidden = true;
  for (const [name, value] of Object.entries(props.attrs ?? {})) node.setAttribute(name, value);
  for (const [name, value] of Object.entries(props.dataset ?? {})) node.dataset[name] = value;
  for (const child of children.flat()) {
    if (child === null || child === undefined || child === false) continue;
    node.append(typeof child === 'string' ? document.createTextNode(child) : child);
  }
  return node;
}

const HIDDEN_CHARS = /[\u0000-\u0008\u000b-\u001f\u007f-\u009f\u200b-\u200f\u202a-\u202e\u2066-\u2069\ufeff]/g;

/**
 * Text from an agent or a runner as the page shows it: control, bidirectional and zero-width characters become
 * `\uXXXX` so they cannot move the cursor, flip the text or hide anything (newline and tab stay).
 */
export function escapeText(text) {
  return String(text).replace(HIDDEN_CHARS, (c) => `\\u${c.charCodeAt(0).toString(16).toUpperCase().padStart(4, '0')}`);
}

/** Stable visual identifiers. Names stay visible as text alongside these decorative initials. */
export function avatar(name) {
  return el('span', {
    className: 'avatar',
    attrs: { 'aria-hidden': 'true' },
    dataset: { initial: name.charAt(0).toUpperCase(), tone: tone(name) },
  });
}

export function tone(name) {
  let hash = 0;
  for (const char of name) hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
  return hash % 6;
}

/** Replaces all children of `node`. */
export function replaceChildren(node, ...children) {
  node.replaceChildren(...children.flat().filter((c) => c !== null && c !== undefined && c !== false));
}

/** "40m", "3h", "2d" for the time elapsed since `iso` (minimum "0m"). */
export function age(iso, now = Date.now()) {
  const minutes = Math.max(0, Math.floor((now - Date.parse(iso)) / 60000));
  if (minutes < 60) return `${minutes}m`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours}h`;
  return `${Math.floor(hours / 24)}d`;
}

/** Local "HH:mm" (same day) or "MMM d HH:mm". */
export function shortTime(iso) {
  const date = new Date(iso);
  const time = date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false });
  if (date.toDateString() === new Date().toDateString()) return time;
  return `${date.toLocaleDateString([], { month: 'short', day: 'numeric' })} ${time}`;
}

/** Fills a <select> with options [{value, label}], keeping the current value when it still exists. */
export function setOptions(select, options) {
  const current = select.value;
  replaceChildren(select, options.map((o) => el('option', { text: o.label, attrs: { value: o.value } })));
  select.value = options.some((o) => o.value === current) ? current : options[0]?.value ?? '';
}

/** Preserve focus and typed answers by leaving unchanged rows in place. */
export function reconcileRows(list, rows, items, key, build, update) {
  const keep = new Set(items.map(key));
  for (const [id, row] of rows) {
    if (keep.has(id)) continue;
    row.li.remove();
    rows.delete(id);
  }
  let next = list.firstElementChild;
  for (const item of items) {
    const id = key(item);
    let row = rows.get(id);
    if (!row) {
      row = build(item);
      rows.set(id, row);
    } else update(row, item);
    if (row.li !== next) list.insertBefore(row.li, next);
    next = row.li.nextElementSibling;
  }
}

/** Focus the destination without activating a decision or adding an extra tab stop. */
export function focusRow(node) {
  node.tabIndex = -1;
  node.focus();
  node.scrollIntoView({ block: 'center' });
}
