import { signInErrorText } from '../../web/src/labels';
import { page } from './fullSite';

/**
 * Single sign-on in the phone version on the web (docs/SPEC.md 4.44): the website's own round trip, never the app's
 * (`handover.ts`). The server sets the browser's cookie and sends it back to `/phone/`, or to `/phone/?error=<code>` when it
 * refused, which it does only for exactly this return (`OidcSetup.FailureTarget`).
 */
export const leaveToSignOn = () => page.open('/api/auth/oidc/start?returnUrl=/phone/');

/** The words for the refusal this page was opened with, or ''. Its code is taken out of the address, so they are said once. */
export function takeRefusal(): string {
  const code = new URLSearchParams(window.location.search).get('error');
  if (code === null) return '';
  window.history.replaceState(window.history.state, '', window.location.pathname);
  return signInErrorText(code);
}
