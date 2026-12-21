import { describe, expect, it } from 'vitest';

/**
 * The windows and the budget page's Rename box (owner, 2 December 2026) are drawn by the mock-up's own block at the end of
 * dosh.css, ported line for line. jsdom has no layout, so the rules are checked from the files on disk.
 */
async function files() {
  // Node's types are not in the client's build, hence the casts.
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return {
    client: fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8'),
    mockup: fs.readFileSync(`${cwd}/../../mockups/assets/dosh.css`, 'utf8'),
  };
}
const START = '/* Category, Income and Payees windows (owner, 2 December 2026).';

const MENU_AND_DRAG = '/* Categories window: the row menu and drag to reorder (owner, 21 December 2026).';

describe('the Categories window’s row menu and drag rules', () => {
  it('are in the client rule for rule as in the mock-up, just before the windows’ block', async () => {
    const { client, mockup } = await files();
    const block = (css: string) => {
      const at = css.indexOf(MENU_AND_DRAG), end = css.indexOf(START);
      expect(at).toBeGreaterThan(0);
      expect(end).toBeGreaterThan(at);
      return css.slice(at, end).trim();
    };
    expect(block(client)).toBe(block(mockup));
  });
});

describe('the windows’ stylesheet block', () => {
  it('is in the client rule for rule as in the mock-up, and nothing follows it in either', async () => {
    const { client, mockup } = await files();
    const block = (css: string) => {
      const at = css.indexOf(START);
      expect(at).toBeGreaterThan(0);
      return css.slice(at).trim();
    };
    expect(block(client)).toBe(block(mockup));
  });

  it('gives the Rename box and its refusal no width of their own, so a column never widens while a name is edited', async () => {
    const { client } = await files();
    const rule = (selector: string) => {
      const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
      const found = client.match(new RegExp(`(?:^|[\\s}])${escaped} \\{([^}]*)\\}`, 'm'));
      expect(found, selector).not.toBeNull();
      return (found as RegExpMatchArray)[1] ?? '';
    };
    const box = rule('.rowrename');
    expect(box).toContain('width: 100%;');
    expect(box).not.toMatch(/(?:^|[;\s])(?:min-)?width: \d+px/);
    const err = rule('.name .renameerr, .tile .renameerr');
    expect(err).toContain('width: 0;');
    expect(err).toContain('min-width: 100%;');
  });
});
