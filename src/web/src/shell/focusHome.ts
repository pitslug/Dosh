/**
 * Where the focus goes when a dialog or window closes and the control that opened it has gone (SPEC 4.38): one rule for the
 * account dialog and the budget's windows. First a place the page marks as its own (`data-focus-home`: Getting started's open
 * step, or its heading), then a register page's heading, then the budget page's month, then the budget menu.
 */
export function focusHome(): void {
  const el = document.querySelector<HTMLElement>('[data-focus-home]')
    ?? document.querySelector<HTMLElement>('.acct-head h1')
    ?? document.querySelector<HTMLElement>('.mline .mpick')
    ?? document.querySelector<HTMLElement>('.budgetname');
  el?.focus();
}
