/** The places `focusHome` tries, in order. The mock-up's window fallback (`mockups/assets/windows.js`) keeps the same list. */
export const FOCUS_HOMES = ['[data-focus-home]', '.acct-head h1', '.mline .mpick', '.budgetname'] as const;

/**
 * Where the focus goes when a dialog or window closes and the control that opened it has gone (SPEC 4.38): one rule for the
 * account dialog and the budget's windows. First a place the page marks as its own (`data-focus-home`: Getting started's open
 * step, or its heading), then a register page's heading, then the budget page's month, then the budget menu. Each is tried in
 * turn: one that is there but cannot take the focus (disabled, or a heading with no `tabIndex`) is passed over.
 */
export function focusHome(): void {
  for (const selector of FOCUS_HOMES) {
    const el = document.querySelector<HTMLElement>(selector);
    if (!el) continue;
    el.focus();
    if (document.activeElement === el) return;
  }
}
