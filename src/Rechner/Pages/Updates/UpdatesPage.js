// The list and the page of one update. The keys show their jobs themselves (the base's job key and swap), so this script does only what they cannot: the package table swaps in place, a restart is asked for again, and the name of a
// restart row opens its question like its key does (so "yes" goes on in the list).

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
  if (address.origin !== location.origin || address.pathname !== location.pathname || address.hash !== '#pakete' && !link.closest('.filterbar')) return;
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

document.addEventListener('click', (event) => {
  const name = event.target instanceof Element ? event.target.closest('.ur-row[data-id^="restart:"] a.ur-name[data-dialog]') : null;
  const key = name?.closest('.ur-row').querySelector('b-jobkey a[data-dialog]');
  if (!key || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
  event.preventDefault();
  key.click();
}, true);
