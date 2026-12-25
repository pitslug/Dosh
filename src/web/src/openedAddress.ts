/** The query the Windows app adds to the bare address it opens (docs/SPEC.md 4.34, "Pages left behind"), as `PageAddress` in Tray.Rules names it. */
export const OPENED_QUERY = 'opened';

/**
 * Takes it out of the address again, in place: no load and no new entry in the history. Run before anything reads the address,
 * so the page starts from the bare one. What else is there stays as it was written. True when it was there: the tray opened
 * this page.
 */
export function tidyOpenedAddress(): boolean {
  const { pathname, search, hash } = window.location;
  const parts = search.slice(1).split('&'), kept = parts.filter((p) => p.split('=')[0] !== OPENED_QUERY);
  if (pathname !== '/' || kept.length === parts.length) return false;
  window.history.replaceState(window.history.state, '', pathname + (kept.length ? `?${kept.join('&')}` : '') + hash);
  return true;
}
