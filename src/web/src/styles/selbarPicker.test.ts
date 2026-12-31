import { describe, expect, it } from 'vitest';

/**
 * The selection bar is dark with white text, and a box inherits its text colour. The category box there is white, so its
 * words would be white on white. The rule is checked from the file on disk. Its list is drawn at the end of the page, outside
 * the bar.
 */
describe('the selection bar category picker', () => {
  const read = async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    return fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');
  };

  it('has dark text on its white box', async () => {
    expect(await read()).toMatch(/^\.selbar \.bcat input\[type=text\] \{[^}]*color: var\(--ink\)/m);
  });
});
