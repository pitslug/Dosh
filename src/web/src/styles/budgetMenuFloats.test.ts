import { describe, expect, it } from 'vitest';

/**
 * The budget menu in the side panel floats over the accounts list (owner, 8 December 2026). It once sat in the flow
 * because the fixed frame makes every child of the page scroll, which would clip an absolutely positioned menu. The
 * pane now scrolls nothing; the list under the budget name does. jsdom lays nothing out, so the rules are read from disk.
 */
async function read(path: string): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(p: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/${path}`, 'utf8');
}

describe.each([['src/styles/tokens-and-layout.css'], ['../../mockups/assets/dosh.css']])('budget menu floats in the side panel: %s', (file) => {
  it('is absolutely positioned under the name, with a shadow, and the side panel never makes it static', async () => {
    const css = await read(file);
    expect(css).toMatch(/^\.budgetmenu \{[^}]*position: absolute; top: calc\(100% - 6px\); left: 0; right: 0;[^}]*box-shadow: 0 8px 24px/m);
    expect(css).not.toMatch(/\.accounts \.budgetmenu \{[^}]*position: static/);
    expect(css).not.toMatch(/\.accounts \.budgetmenu \{[^}]*box-shadow: none/);
  });

  it('keeps the pane unclipped in the fixed frame and scrolls the list below the budget name instead', async () => {
    const css = await read(file);
    expect(css).toMatch(/body\.app main\.shell > \.accounts \{[^}]*overflow: visible/);
    expect(css).toMatch(/body\.app \.accounts \.acct-scroll \{[^}]*overflow: auto/);
    expect(css).toMatch(/\.budgetpick \{ position: relative;/);
  });
});
