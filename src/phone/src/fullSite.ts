import { chooseTheFullSite } from './store';

/** Where the browser goes. An object, so that a test can stand in for the browser leaving the page. */
export const page = { open: (path: string) => { window.location.assign(path); } };

/** The web version's Full site (docs/SPEC.md 4.44): remember the choice, then open the website in the same window. */
export function openFullSite(): void {
  chooseTheFullSite();
  page.open('/');
}
