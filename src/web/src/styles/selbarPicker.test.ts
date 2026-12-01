import { describe, expect, it } from 'vitest';

/**
 * The selection bar is dark with white text, and a select inherits its text colour. The category picker's box is
 * white, so its words and its whole list were white on white. The rule is checked from the file on disk.
 */
describe('the selection bar category picker', () => {
  const read = async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    return fs.readFileSync(`${cwd}/src/styles/app.css`, 'utf8');
  };

  it('has dark text on its white box', async () => {
    expect(await read()).toMatch(/^\.selbar \.catpick \{[^}]*color: var\(--ink\)/m);
  });

  it('gives its list dark text on white too, whatever the browser does with the box colour', async () => {
    expect(await read()).toMatch(/^\.selbar \.catpick option \{[^}]*color: var\(--ink\);[^}]*background: #fff/m);
  });
});
