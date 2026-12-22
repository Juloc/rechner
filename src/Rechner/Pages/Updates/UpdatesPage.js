// While something runs the region of the page reads itself again; the first key of the pill stands outside it. Its words follow the region (data-pill), and when the run has ended the page is read once more, so the
// keys, the count in the menu and the facts are the server's. Without script the page refreshes itself.
let running = false;

function follow() {
  const now = document.querySelector('[data-pill]');
  if (!now) return;
  const words = now.dataset.pill;
  const was = running;
  running = !!document.querySelector('.ur-row.is-run, .ud-head[data-running]');
  if (was && !running && !document.querySelector(':popover-open')) { location.reload(); return; }
  if (!words) return;
  for (const key of document.querySelectorAll('.top-act.top-main')) {
    const label = key.querySelector('.act-label');
    if (label) { if (label.textContent !== words) label.textContent = words; }
    else if (key.getAttribute('aria-label') !== words) { key.setAttribute('aria-label', words); key.title = words; }
  }
}

new MutationObserver(follow).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-pill'] });
follow();
