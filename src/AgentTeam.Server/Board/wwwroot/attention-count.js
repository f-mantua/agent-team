// Fixed artwork: no project data in the favicon. The double outline works on light and dark tabs.
const mark = 'data:image/svg+xml,' + encodeURIComponent(
  '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16">' +
  '<circle cx="8" cy="8" r="7" fill="#ffbc36" stroke="#111827" stroke-width="2"/>' +
  '<path stroke="#111827" stroke-width="2" d="M8 3v6m0 1v2"/></svg>');

export function createAttentionCount() {
  const count = document.querySelector('[data-testid="nav-attention-count"]');
  const icon = document.querySelector('link[rel="icon"]');
  const original = icon.getAttribute('href');
  const title = document.title;
  return (project, total) => {
    const base = project ? `${project} · ${title}` : title;
    const next = total ? `(${total}) ${base}` : base;
    if (document.title !== next) document.title = next;
    const href = total ? mark : original;
    if (icon.getAttribute('href') !== href) icon.setAttribute('href', href);
    count.hidden = !total;
    if (count.textContent !== String(total)) count.textContent = String(total);
  };
}
