import { describe, expect, it } from 'vitest';
import type { Figures } from '../../api/types';
import { availableClass } from './pill';

const fig = (availableCents: number, status: Figures['status']) => ({ availableCents, status }) as Figures;

describe('the Available box', () => {
  it('is grey when a category holds nothing and nothing is wrong: $0.00 is not good news (owner, 3 December 2026)', () => {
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

  it('is a light grey box with dark grey words, in the app and the mock-up alike', async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      expect(fs.readFileSync(file, 'utf8')).toContain('.pill.zero { background: #e3e9e7; color: #4a5a60; }');
    }
  });
});
