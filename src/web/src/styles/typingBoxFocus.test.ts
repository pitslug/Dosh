import { describe, expect, it } from 'vitest';

// Node's types are not in the client's build, hence the casts.
async function sheets(): Promise<string[]> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`].map((f) => fs.readFileSync(f, 'utf8'));
}

const BOXES = 'input:not([type=checkbox], [type=radio], [type=file], [type=range])';

describe('a box you type in', () => {
  it('never draws the page focus ring: no heavy box round an input, a list or a text area, in the app and the mock-up alike', async () => {
    for (const css of await sheets()) {
      expect(css).toContain(`${BOXES}:focus-visible, select:focus-visible, textarea:focus-visible { outline: none; }`);
    }
  });

  it('shows focus by its own border instead, and a box marked wrong keeps its red one', async () => {
    for (const css of await sheets()) {
      expect(css).toContain(`${BOXES}:not([aria-invalid="true"]):focus-visible, select:not([aria-invalid="true"]):focus-visible, textarea:not([aria-invalid="true"]):focus-visible { border-color: var(--mode); }`);
    }
  });

  it('comes after every other rule, so no later border or ring wins over it', async () => {
    for (const css of await sheets()) {
      const at = css.indexOf(`${BOXES}:focus-visible, select:focus-visible`);
      const after = css.slice(at);
      expect(after.match(/outline:\s*\d/g)).toBeNull();
      expect(after.split('\n').filter((l) => l.trim() && !l.trim().startsWith('/*') && !l.includes('focus-visible')).length).toBe(0);
    }
  });

  it('leaves no ring of its own on a rename box', async () => {
    for (const css of await sheets()) expect(css).not.toContain('.rowrename:focus-visible { outline: 2px');
  });
});
