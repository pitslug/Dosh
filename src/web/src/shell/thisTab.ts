/** Closes this tab, which a browser allows only for one with nothing to go back to. An object, so a test can replace `close`. */
export const thisTab = {
  close: (): void => { window.close(); },
};
