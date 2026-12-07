/**
 * Sends the browser to the address Connect answered (openfeed's authorisation page). Its own module, so tests capture it
 * and nothing leaves the page.
 */
export function leaveFor(url: string): void {
  window.location.assign(url);
}
