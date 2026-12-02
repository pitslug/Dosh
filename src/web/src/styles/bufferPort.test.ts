import { describe, expect, it } from 'vitest';

/**
 * The funding boxes and the monthly buffer (owner, 2 December 2026) are drawn by the mock-up's own block at the end of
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
    page: fs.readFileSync(`${cwd}/../../mockups/buffer.html`, 'utf8'),
  };
}
const START = '/* Monthly buffer and the funding boxes (owner, 2 December 2026; mockups/buffer.html).';

describe('the monthly buffer’s stylesheet block', () => {
  it('is in the client rule for rule as in the mock-up, at the end of both', async () => {
    const { client, mockup } = await files();
    const block = (css: string) => {
      const at = css.indexOf(START);
      expect(at).toBeGreaterThan(0);
      return css.slice(at).trim();
    };
    expect(block(client)).toBe(block(mockup));
    expect(block(client)).toContain('.pair button:focus-visible');
  });

  it('is no longer repeated in the mock-up page itself, which keeps only its state bar', async () => {
    const { page } = await files();
    const style = page.slice(page.indexOf('<style>'), page.indexOf('</style>'));
    expect(style).toContain('.statebar');
    expect(style).not.toContain('.bufmark');
    expect(style).not.toContain('.pair button');
  });
});
