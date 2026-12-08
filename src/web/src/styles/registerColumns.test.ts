import { describe, expect, it } from 'vitest';

/**
 * The register keeps its column widths in edit mode (owner, 1 December 2026). Above phone width the table is laid out
 * from its header alone (`table-layout: fixed`), so no editor, button or row's text can move a column, and every
 * editor in an edit row fills its cell. A px or em width or min-width on an editor would widen a column in an
 * auto-layout table, which is how it went wrong before. jsdom has no layout, so the rules are checked from the files
 * on disk, in the client and the mock-up alike; the widths themselves were measured in a browser.
 */
type Fs = { readFileSync(path: string, encoding: string): string; readdirSync(path: string): string[] };
const read = async () => {
  // Node's types are not in the client's build, hence the casts.
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as Fs;
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  // Every class an input or select in the register's components carries, read from their source.
  const dir = `${cwd}/src/pages/account`;
  const source = fs.readdirSync(dir).filter((f) => f.endsWith('.tsx') && !f.includes('.test.')).map((f) => fs.readFileSync(`${dir}/${f}`, 'utf8')).join('\n');
  const editorClasses = [...source.matchAll(/<(?:input|select|textarea)\b[^>]*?className="([^"]+)"/g)].flatMap((m) => (m[1] ?? '').split(/\s+/));
  return {
    editorClasses,
    client: fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8'),
    app: fs.readFileSync(`${cwd}/src/styles/app.css`, 'utf8'),
    mockup: fs.readFileSync(`${cwd}/../../mockups/assets/dosh.css`, 'utf8'),
  };
};

/** The block that fixes the register's columns, from its comment to the end of its media query. */
const columnsBlock = (css: string): string | undefined =>
  css.match(/\/\* the register keeps its column widths in edit mode[^\n]*\n@media \(min-width: 761px\) \{\n(?: {2}[^\n]*\n)+\}/)?.[0];

/**
 * All accounts' own column widths (mockups/all-accounts.html): an Account column, no running total. Above phone width
 * only, like the register's block, so outside both a stored width still does nothing.
 */
const allAccountsColumnsBlock = (css: string): string | undefined =>
  css.match(/@media \(min-width: 761px\) \{\n {2}\/\* Category is what this view is for[^\n]*\n(?: {2}[^\n]*\n)+\}/)?.[0];

/** The block that keeps every idle register row to one line, from its comment to the end of its media query. */
const thinRowsBlock = (css: string): string | undefined =>
  css.match(/\/\* every idle register row is one line[^\n]*\n@media \(min-width: 761px\) \{\n(?: {2}[^\n]*\n)+\}/)?.[0];

/** Every rule (selector and body) in a stylesheet, media queries flattened. */
const rules = (css: string) =>
  [...css.replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/([^{}]+)\{([^{}]*)\}/g)].map((m) => ({ selector: (m[1] ?? '').trim(), body: m[2] ?? '' }));

describe('the register\'s columns', () => {
  it('are fixed by the header above phone width, the same lines in the client and the mock-up', async () => {
    const { client, mockup } = await read();
    const block = columnsBlock(client);
    expect(block).toBeTruthy();
    expect(columnsBlock(mockup)).toBe(block);
    expect(block).toContain('.reg table { table-layout: fixed;');
    // The hidden running total keeps a column of no width, so an edit row (whose buttons span it and the state
    // column) has as many columns as the header.
    expect(block).toMatch(/\.reg table\.no-run th:nth-child\(9\) \{ display: table-cell; width: 0;/);
  });

  it('give the Payee column room for "Transfer: Home loan" even at the table\'s narrowest', async () => {
    const block = columnsBlock((await read()).client) ?? '';
    const minWidth = Number(block.match(/\.reg table \{ table-layout: fixed; min-width: var\(--reg-min, (\d+)px\); \}/)?.[1]);
    const payeeShare = Number(block.match(/\.reg thead th:nth-child\(4\) \{ width: var\(--col-payee, (\d+)%\); \}/)?.[1]);
    // Measured in Chrome at 13.5 px: the edit row's Payee box shows "Transfer: Home loan" and its list arrow whole
    // in a cell of 200 px (text about 135 px, the box's padding and border 14 px, the arrow about 20 px, the cell's
    // padding 20 px).
    expect(minWidth * payeeShare / 100).toBeGreaterThanOrEqual(200);
  });

  it('never get a fixed width or min-width from a rule that can reach an editor in a row', async () => {
    // A rule can reach an editor when it names the register's inputs, selects or edit rows, names a bare input,
    // select or textarea anywhere, or names a class the register's components put on an input or select (such as
    // `catpick`). Checkboxes are not editors. Any length that is not a percentage counts as fixed.
    const { client, app, mockup, editorClasses } = await read();
    expect(editorClasses).toContain('catpick');
    const classes = new RegExp(`\\.(?:${editorClasses.map((c) => c.replace(/[-]/g, '\\-')).join('|')})\\b`);
    const reachesEditor = (selector: string) => !/checkbox/.test(selector) && (
      (/\.reg\b/.test(selector) && /(tr\.editing|\binput\b|\bselect\b|\btextarea\b)/.test(selector))
      || selector.split(',').some((part) => /^\s*(?:input|select|textarea)(?:\[[^\]]*\])*\s*$/.test(part))
      || classes.test(selector));
    for (const [file, css] of [['tokens-and-layout.css', client], ['app.css', app], ['dosh.css', mockup]] as const) {
      const editors = rules(css).filter(({ selector }) => reachesEditor(selector));
      expect(editors.length, file).toBeGreaterThan(0);
      for (const { selector, body } of editors) {
        expect(body, `${file}: ${selector}`).not.toMatch(/(?:^|[;\s])(?:min-)?width:\s*[\d.]+(?:px|em|rem|ch|ex|vw|vh|vmin|vmax|cm|mm|in|pt|pc)\b/);
      }
    }
  });

  it('take a stored width from the table\'s custom property, each with the default it had, and have handles only above phone width', async () => {
    const { client, mockup } = await read();
    const block = columnsBlock(client) ?? '';
    for (const [nth, prop, fallback] of [[3, 'date', '100px'], [4, 'payee', '22%'], [5, 'category', 'auto'], [7, 'out', '112px'], [8, 'in', '112px'], [9, 'run', '120px']] as const) {
      expect(block, prop).toContain(`.reg thead th:nth-child(${nth}) { width: var(--col-${prop}, ${fallback}); }`);
    }
    // All accounts' block exists in both, above phone width, and gives its Account column a width.
    expect(allAccountsColumnsBlock(client)).toContain('.reg table.allacc thead th:nth-child(4) { width: var(--col-account, 116px); }');
    expect(allAccountsColumnsBlock(client)).toBe(allAccountsColumnsBlock(mockup));
    // Note (the sixth) never gets a width: it takes what is left.
    expect(block).not.toMatch(/th:nth-child\(6\) \{ width/);
    // The link icon's column (SPEC 4.19), right after the tick box's: a fixed narrow width, no stored width and no handle.
    expect(block).toContain('.reg thead th:nth-child(2) { width: 28px; }');
    expect(block).not.toMatch(/th:nth-child\(2\) \{ width: var/);
    expect(block).toMatch(/\.colgrip \{ display: block;/);
    for (const css of [client, mockup]) {
      // Outside the block the handles are not drawn, so at phone width there are none and stored widths do nothing.
      const outside = css.replace(columnsBlock(css) ?? '', '').replace(allAccountsColumnsBlock(css) ?? '', '');
      expect(rules(outside).find(({ selector }) => selector === '.colgrip')?.body).toMatch(/display: none;/);
      expect(outside).not.toMatch(/var\(--col-/);
    }
  });

  it('hold every idle row to one line of the same height above phone width, the same lines in the client and the mock-up', async () => {
    // Owner, 1 December 2026: thin rows. Text that does not fit ends in an ellipsis and never wraps; the edit row and
    // the unlock prompt are left out, so their editors, buttons and words keep their own height.
    const { client, mockup } = await read();
    const block = thinRowsBlock(client);
    expect(block).toBeTruthy();
    expect(thinRowsBlock(mockup)).toBe(block);
    const idle = rules(block ?? '').find(({ selector }) => selector === '.reg tbody tr:not(.editing):not(.unlock) td');
    expect(idle?.body).toMatch(/white-space: nowrap;/);
    expect(idle?.body).toMatch(/overflow: hidden;/);
    expect(idle?.body).toMatch(/text-overflow: ellipsis;/);
    expect(rules(block ?? '').find(({ selector }) => selector === '.reg tbody tr:not(.editing):not(.unlock)')?.body).toMatch(/height: \d+px;/);
  });

  it('cut a money figure short with an ellipsis rather than paint it over the next cell', async () => {
    const { client, mockup } = await read();
    for (const css of [client, mockup]) {
      const rule = rules(css).find(({ selector }) => selector === '.reg td.num');
      expect(rule?.body).toMatch(/overflow: hidden;/);
      expect(rule?.body).toMatch(/text-overflow: ellipsis;/);
    }
  });
});
