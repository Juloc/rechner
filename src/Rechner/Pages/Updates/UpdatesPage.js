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

// The package table: a filter, the search and "show all" swap the table in place (the address follows), so the page stays where it is. Any fault: the plain way (the address leads to the table).
async function swap(address) {
  const box = document.getElementById('pakete');
  try {
    const answer = await fetch(address, { credentials: 'same-origin', headers: { Accept: 'text/html' } });
    if (!answer.ok) throw new Error('status ' + answer.status);
    const next = new DOMParser().parseFromString(await answer.text(), 'text/html').getElementById('pakete');
    if (!box || !next) throw new Error('no part');
    for (const script of next.querySelectorAll('script')) script.remove();
    box.style.minHeight = box.offsetHeight + 'px';      // a shorter list does not pull the page up
    const place = scrollY;
    box.replaceChildren(...[...next.childNodes].map((n) => document.importNode(n, true)));
    history.replaceState(history.state, '', address.pathname + address.search);
    scrollTo(0, place);
  } catch { location.assign(address); }
}

document.addEventListener('click', (event) => {
  const link = event.target instanceof Element ? event.target.closest('#pakete a[href]') : null;
  if (!link || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
  const address = new URL(link.href, location.href);
  if (address.origin !== location.origin || address.pathname !== location.pathname || address.hash !== '#pakete') return;
  event.preventDefault();
  swap(address);
});

document.addEventListener('submit', (event) => {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || form.method !== 'get' || !form.closest('#pakete')) return;
  event.preventDefault();
  const address = new URL(form.action, location.href);
  address.search = new URLSearchParams(new FormData(form)).toString();
  swap(address);
});

// A restart: the machine may be the one this server runs on, so the stream of the page may be gone. The row is asked for again every few seconds; an ask that fails changes nothing.
setInterval(() => {
  if (document.querySelector('.ur-row.is-run[data-id^="restart:"]')) document.querySelector('b-region')?.refresh?.();
}, 3000);

new MutationObserver(follow).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-pill'] });
follow();
restore();
