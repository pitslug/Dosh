/**
 * The web version's name (docs/SPEC.md 4.44): the page names no app of its own (ground rule 6), so it takes the server's
 * (`/auth/config`'s `appName`) for its title and for the name a home-screen icon is given.
 */
let name = '';

/** The server's app name, once read; empty until then. */
export const pageName = () => name;

export function namePage(appName: string): void {
  name = appName;
  document.title = appName;
  let tag = document.querySelector('meta[name="apple-mobile-web-app-title"]');
  if (!tag) {
    tag = document.createElement('meta');
    tag.setAttribute('name', 'apple-mobile-web-app-title');
    document.head.appendChild(tag);
  }
  tag.setAttribute('content', appName);
}
