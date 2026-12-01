import { describe, expect, it } from 'vitest';

/**
 * Typing an allocation must not change the budget table's column widths or the row's height. The box you type in
 * lies over the figure it replaces, which stays in place unseen and keeps the cell its size; a box with a width of
 * its own widened the Allocated column by about 40 px and squeezed every other column. jsdom has no layout, so the
 * rules are checked from the files on disk, in the client and the mock-up alike.
 */
describe('the allocation box', () => {
  it('lies over the unseen figure it replaces and has no width of its own, in the client and the mock-up', async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const files = [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`];
    const rules = files.map((file) => {
      const css = fs.readFileSync(file, 'utf8');
      const rule = (selector: string) => {
        const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        const found = css.match(new RegExp(`(?:^|[\\s}])${escaped} \\{([^}]*)\\}`, 'm'));
        expect(found, `${selector} in ${file}`).not.toBeNull();
        return (found as RegExpMatchArray)[1];
      };
      return { box: rule('.alloc-box'), figure: rule('.alloc-fig'), input: rule('input.alloc') };
    });

    for (const { box, figure, input } of rules) {
      // The box is the figure's own button box, positioned so the input can lie over it.
      expect(box).toContain('display: inline-block;');
      expect(box).toContain('position: relative;');
      // ...as wide as the cell (its -4px side margins taken back), with the figure at the right as before. A
      // percentage width does not count towards a table column's content size, so the column keeps its width.
      expect(box).toContain('width: calc(100% + 8px);');
      expect(box).toContain('text-align: right;');
      // The figure keeps its space but is not seen.
      expect(figure).toContain('visibility: hidden;');
      // The input takes no space and fills the figure's box exactly, the dashed underline included.
      expect(input).toContain('position: absolute;');
      expect(input).toMatch(/top: 0;[^}]*left: 0;/);
      expect(input).toContain('width: 100%;');
      expect(input).toContain('height: calc(100% + 1px);');
      expect(input).toContain('text-align: right;');
      expect(input).not.toMatch(/(?:^|[;\s])(?:min-)?width: \d+px/);
    }
    // Rule for rule the same in the client and the mock-up.
    expect(rules[0]).toEqual(rules[1]);
  });
});
