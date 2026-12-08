import { describe, expect, it } from 'vitest';

/**
 * A width stored on a wide screen must not leave the budget page empty on a narrow one (review, 8 December 2026): both panels
 * are clamped in the stylesheet where the layout reads them, to a share of what the viewport leaves after the table's own
 * least room. The numbers are read from the stylesheet and worked here, so a change to either is seen.
 */
async function sheet(file: string) {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/${file}`, 'utf8');
}
const ACCOUNTS = /^\.shell\.side \{ grid-template-columns: min\(var\(--panel-w, 264px\), max\((\d+)px, calc\(\(100vw - (\d+)px\) \* ([\d.]+)\)\)\) minmax\(0, 1fr\); \}/m;
const DETAIL = /^\.inner \{[^}]*grid-template-columns: minmax\(0, 1fr\) min\(var\(--detail-w, 320px\), max\((\d+)px, calc\(\(100vw - (\d+)px\) \* ([\d.]+)\)\)\);/m;

describe.each([['src/styles/tokens-and-layout.css'], ['../../mockups/assets/dosh.css']])('the panels\' widths where the layout reads them: %s', (file) => {
  it('is a share of the viewport, never the stored width alone', async () => {
    const css = await sheet(file);
    expect(css).toMatch(ACCOUNTS);
    expect(css).toMatch(DETAIL);
  });

  it('keeps the budget table whole (447 px at least, from 900 px) with defaults and with the widest stored widths, and as wide as it can be at 800', async () => {
    const css = await sheet(file);
    const a = ACCOUNTS.exec(css), d = DETAIL.exec(css);
    const side = (vw: number, stored: number) => Math.min(stored, Math.max(Number(a?.[1]), (vw - Number(a?.[2])) * Number(a?.[3])));
    const detail = (vw: number, stored: number) => Math.min(stored, Math.max(Number(d?.[1]), (vw - Number(d?.[2])) * Number(d?.[3])));
    // The page's side padding is 20 px each side, its gaps 16 px: accounts | page, and table | category panel.
    const table = (vw: number, accounts: number, category: number) => vw - 40 - side(vw, accounts) - 16 - 16 - detail(vw, category);
    for (const vw of [900, 1000, 1100, 1400, 1600]) {
      expect(table(vw, 264, 320)).toBeGreaterThanOrEqual(447);   // both at default
      expect(table(vw, 420, 520)).toBeGreaterThanOrEqual(447);   // both stored at their widest
    }
    expect(table(800, 264, 320)).toBeGreaterThanOrEqual(340);    // the floors (170 and 200 px) hold the panels readable; the table scrolls
    expect(table(800, 420, 520)).toBe(table(800, 264, 320));      // a width stored on a wide screen changes nothing at 800
    expect(side(800, 420)).toBeLessThan(200);
    // Wide enough, the person's widths are kept as they are, the widest included.
    expect(side(1200, 264)).toBe(264);
    expect(detail(1200, 320)).toBe(320);
    expect(side(1600, 420)).toBe(420);
    expect(detail(1600, 520)).toBe(520);
  });
});
