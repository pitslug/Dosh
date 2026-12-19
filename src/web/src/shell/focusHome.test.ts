import { afterEach, describe, expect, it } from 'vitest';
import { FOCUS_HOMES, focusHome } from './focusHome';

// The fallback for a dialog or window whose opener has gone (SPEC 4.38): each place in turn, moving on from one that is
// there but cannot take the focus.
function page(html: string) {
  document.body.innerHTML = html;
  (document.activeElement as HTMLElement | null)?.blur();
}

const MENU = '<div class="budgetpick"><button type="button" class="budgetname">Household</button></div>';
const MONTH = '<div class="mline"><span class="mname"><h1><button type="button" class="mpick">Dec</button></h1></span></div>';

afterEach(() => { document.body.innerHTML = ''; });

describe('focusHome', () => {
  it('takes the page’s own place first', () => {
    page(`${MENU}<header class="acct-head"><h1 tabindex="-1">Everyday</h1></header><button type="button" data-focus-home>Set up pay</button>`);
    focusHome();
    expect(document.activeElement?.textContent).toBe('Set up pay');
  });

  it('takes a register page’s heading when it can take the focus', () => {
    page(`${MENU}<header class="acct-head"><h1 tabindex="-1">Everyday</h1></header>`);
    focusHome();
    expect(document.activeElement?.textContent).toBe('Everyday');
  });

  it('takes the budget page’s month when nothing before it is there', () => {
    page(`${MENU}${MONTH}`);
    focusHome();
    expect(document.activeElement?.className).toBe('mpick');
  });

  it('takes the budget menu when nothing else is there', () => {
    page(MENU);
    focusHome();
    expect(document.activeElement?.className).toBe('budgetname');
  });

  it('moves on from a heading that cannot take the focus', () => {
    page(`${MENU}<header class="acct-head"><h1>All accounts</h1></header>`);
    focusHome();
    expect(document.activeElement?.className).toBe('budgetname');
  });

  it('moves on from a place of the page’s own that is disabled', () => {
    page(`${MENU}${MONTH}<button type="button" data-focus-home disabled>Set up pay</button>`);
    focusHome();
    expect(document.activeElement?.className).toBe('mpick');
  });
});

// The mock-up is the design reference: its window fallback tries the same places in the same order, passing over one that
// cannot take the focus.
describe('the mock-up’s window fallback', () => {
  it('is the same chain as focusHome', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const source = fs.readFileSync(`${cwd}/../../mockups/assets/windows.js`, 'utf8');
    expect(source).toContain(`const FOCUS_HOMES = [${FOCUS_HOMES.map((x) => `'${x}'`).join(', ')}];`);
    expect(source).toContain('for (const s of FOCUS_HOMES) { const el = $(s); if (!el) continue; el.focus(); if (document.activeElement === el) return; }');
    expect(source).not.toContain('menuBtn');
  });
});
