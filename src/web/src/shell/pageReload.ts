/** Reloads the page: the installing screen's last step (docs/SPEC.md 4.36). An object, so a test can replace `now`. */
export const pageReload = {
  now: (): void => { window.location.reload(); },
};
