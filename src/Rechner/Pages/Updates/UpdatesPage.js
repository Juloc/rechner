// The list and the page of one update: while something runs their regions read themselves again, but the first key of the pill stands outside them. Its words follow the region (data-pill), and when the run has ended the page is read once more, so
// the keys, the count in the menu and the facts are the server's. The page of the system packages is not read again (data-end: what the key says then): its table, size and contents stay as they were until it is opened anew. Without script the
// page refreshes itself. And a key that posts (update, skip, show again) leaves the page at its place: the place is kept over the post in sessionStorage.
const PLACE = 'rechner.updates.place';
let running = false;

function follow() {
  const now = document.querySelector('[data-pill]');
  if (!now) return;
  let words = now.dataset.pill;
  const was = running;
  running = now.dataset.run === '1';
  if (was && !running && !document.querySelector(':popover-open')) {
    if (now.dataset.end === undefined) { location.reload(); return; }
    words = now.dataset.end;
  }
  if (!words) return;
  for (const key of document.querySelectorAll('.top-act.top-main')) {
    const label = key.querySelector('.act-label');
    if (label) { if (label.textContent !== words) label.textContent = words; }
    else if (key.getAttribute('aria-label') !== words) { key.setAttribute('aria-label', words); key.title = words; }
  }
}

function restore() {
  let kept = null;
  try { kept = JSON.parse(sessionStorage.getItem(PLACE)); sessionStorage.removeItem(PLACE); } catch { return; }
  if (!kept || kept.path !== location.pathname || Date.now() - kept.at > 30000) return;
  history.scrollRestoration = 'manual';
  scrollTo(0, kept.y);
  requestAnimationFrame(() => scrollTo(0, kept.y));
}

document.addEventListener('submit', (event) => {
  if (event.target.method !== 'post') return;
  event.target.querySelector('input[name=at]')?.remove();      // that is for the page without script: it would make the browser jump to the machine
  try { sessionStorage.setItem(PLACE, JSON.stringify({ path: location.pathname, y: scrollY, at: Date.now() })); } catch { /* no place kept */ }
}, true);

new MutationObserver(follow).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-pill'] });
follow();
restore();
