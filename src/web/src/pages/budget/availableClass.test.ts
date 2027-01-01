import { describe, expect, it } from 'vitest';
import type { Figures } from '../../api/types';
import { availableClass } from '../../budget/logic';

const fig = (availableCents: number, status: Figures['status'], snoozedCents = 0, items: unknown[] = []) => ({ figures: { availableCents, status, snoozedCents }, items });

describe('the Available box', () => {
  it('is the quiet pill when a category holds nothing and nothing is wrong: $0.00 is not good news (owner, 3 December 2026)', () => {
    expect(availableClass(fig(0, 'covered'))).toBe('zero');
  });

  it('keeps its warning at $0.00 while the category is short', () => {
    expect(availableClass(fig(0, 'short'))).toBe('short');
  });

  it('is unchanged for every category that holds something or is overspent', () => {
    expect(availableClass(fig(1, 'covered'))).toBe('ok');
    expect(availableClass(fig(5000, 'short'))).toBe('short');
    expect(availableClass(fig(-1, 'overspent'))).toBe('over');
  });

  it('is grey while the need is snoozed, whatever it holds, but still says overspent; a category of line items has its own status', () => {
    expect(availableClass(fig(0, 'covered', 500))).toBe('snoozed');
    expect(availableClass(fig(300, 'covered', 500))).toBe('snoozed');
    expect(availableClass(fig(-1, 'overspent', 500))).toBe('over');
    expect(availableClass(fig(300, 'covered', 500, [{}]))).toBe('ok');
    expect(availableClass(fig(300, 'short', 500, [{}]))).toBe('short');
  });

  it('is a quiet outline with muted, regular-weight words, clearly apart from the coloured pills, in the app and the mock-up alike', async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      const css = fs.readFileSync(file, 'utf8');
      expect(css).toContain('.pill.zero { background: none; box-shadow: inset 0 0 0 1px var(--line); color: var(--muted); font-weight: 400; }');
      // The coloured pills keep their fill and their bold.
      expect(css).toContain('.pill { display: inline-block; min-width: 92px; text-align: right; padding: 3px 10px; border-radius: 999px; font-weight: 600; }');
      expect(css).toContain('.pill.ok { background: var(--now-bg); color: var(--ok); }');
      // A snoozed category is grey, on the Board's tile as in the list.
      expect(css).toMatch(/^\.pill\.snoozed \{/m);
      expect(css).toContain('.tile.snoozed .big { color: var(--muted); } .tile.snoozed .meter i { background: var(--muted); }');
    }
  });
});
