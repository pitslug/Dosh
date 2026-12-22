import { describe, expect, it } from 'vitest';

// The show-password eye and the budget menu's Phone version (SPEC 4.44) are drawn by the mock-up's rules, ported line
// for line. jsdom lays nothing out, so the rules are read from disk.
async function read(path: string): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(p: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/${path}`, 'utf8');
}

const block = (css: string) => {
  const at = css.indexOf('/* Showing a password');
  expect(at).toBeGreaterThan(-1);
  return css.slice(at, css.indexOf('\n\n', at));
};

describe('the show-password eye and Phone version', () => {
  it('are the same rules in the mock-up and the app', async () => {
    const mock = block(await read('../../mockups/assets/dosh.css'));
    const app = block(await read('src/styles/tokens-and-layout.css'));
    expect(app).toBe(mock);
  });

  it.each([['../../mockups/assets/dosh.css'], ['src/styles/tokens-and-layout.css']])('%s: the eye sits inside the box at its right edge, which leaves room for it', async (file) => {
    const css = block(await read(file));
    expect(css).toMatch(/\.pwbox \{[^}]*position: relative;/);
    expect(css).toMatch(/\.pwbox > input\[type\] \{[^}]*padding-right: /);
    expect(css).toMatch(/\.pweye \{[^}]*position: absolute;[^}]*right: /);
  });

  it.each([['../../mockups/assets/dosh.css'], ['src/styles/tokens-and-layout.css']])('%s: Phone version shows only on a touch screen of phone width', async (file) => {
    const css = block(await read(file));
    expect(css).toMatch(/\.budgetmenu \.bmphone \{ display: none; \}/);
    expect(css).toMatch(/@media \(max-width: 760px\) and \(pointer: coarse\) \{ \.budgetmenu \.bmphone \{ display: block; \} \}/);
  });
});
