import { describe, expect, it } from 'vitest';

/**
 * A selection bar is kept mounted, out of sight, while a question about its change of category is asked, so its chosen
 * category survives Keep (review, 4 December 2026). `.selbar` sets its own display, which beats the browser's `[hidden]`
 * rule, so the hidden bar needs one of its own. The rule is checked from the file on disk.
 */
describe('a hidden selection bar', () => {
  const read = async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    return fs.readFileSync(`${cwd}/src/styles/app.css`, 'utf8');
  };

  it('takes no space', async () => {
    expect(await read()).toMatch(/^\.selbar\[hidden\] \{ display: none; \}/m);
  });
});
