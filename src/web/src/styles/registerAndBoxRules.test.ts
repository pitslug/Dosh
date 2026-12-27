import { describe, expect, it } from 'vitest';

/**
 * Single rules of the stylesheet that jsdom cannot lay out, read from the files on disk, in the client and the mock-up
 * alike (the client's file is ported line for line from the mock-up's).
 */
type Fs = { readFileSync(path: string, encoding: string): string };
const read = async () => {
  // Node's types are not in the client's build, hence the casts.
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as Fs;
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return {
    client: fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8'),
    mockup: fs.readFileSync(`${cwd}/../../mockups/assets/dosh.css`, 'utf8'),
  };
};

/** Every rule (selector and body) in a stylesheet, media queries flattened. */
const rules = (css: string) =>
  [...css.replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/([^{}]+)\{([^{}]*)\}/g)].map((m) => ({ selector: (m[1] ?? '').trim(), body: m[2] ?? '' }));
const selectors = (css: string) => rules(css).flatMap(({ selector, body }) => selector.split(',').map((s) => ({ selector: s.trim(), body })));

describe('the register\'s rules', () => {
  it('keep the Date column on one line but let the unlock prompt\'s spanning cell wrap', async () => {
    const { client, mockup } = await read();
    for (const [file, css] of [['tokens-and-layout.css', client], ['dosh.css', mockup]] as const) {
      // Date is the third cell (after the tick box and the link icon's); the unlock prompt's words and buttons sit in a cell that
      // spans the rest of the row.
      const nowrapSecond = selectors(css).filter(({ selector, body }) => /td:nth-child\(3\)$/.test(selector) && /white-space: nowrap/.test(body));
      expect(nowrapSecond.length, file).toBeGreaterThan(0);
      for (const { selector } of nowrapSecond) expect(selector, file).toMatch(/:not\(\.unlock\)/);
    }
  });

  it('give a split\'s lines in the edit row the same 33 px as the row above them', async () => {
    const { client, mockup } = await read();
    for (const [file, css] of [['tokens-and-layout.css', client], ['dosh.css', mockup]] as const) {
      const heights = selectors(css).filter(({ selector, body }) => /tr\.editing/.test(selector) && /(?:^|[\s;])height: 33px/.test(body));
      expect(heights.length, file).toBeGreaterThan(0);
      for (const { selector } of heights) expect(selector, file).not.toMatch(/:not\(\.split\)/);
    }
  });
});

describe('the move and Fund boxes\' lists', () => {
  it('bold only the second span of a two-span option, so the Fund box\'s one-span options keep their own weight', async () => {
    const { client, mockup } = await read();
    for (const [file, css] of [['tokens-and-layout.css', client], ['dosh.css', mockup]] as const) {
      const lastSpan = selectors(css).filter(({ selector }) => /\.move-list li\[role="option"\] span:last-child/.test(selector));
      expect(lastSpan.length, file).toBeGreaterThan(0);
      for (const { selector } of lastSpan) expect(selector, file).toMatch(/span:last-child:not\(:first-child\)$/);
      expect(rules(css).find(({ selector }) => selector === '.fund-box .move-list li[role="option"]')?.body, file).toMatch(/font-weight: 500;/);
    }
  });
});

describe('More options in the category panel', () => {
  it('leaves room above "No earlier months yet.", which follows the heading directly', async () => {
    const { client, mockup } = await read();
    for (const [file, css] of [['tokens-and-layout.css', client], ['dosh.css', mockup]] as const) {
      const style = document.createElement('style');
      style.textContent = css;
      document.head.append(style);
      const box = document.createElement('div');
      box.className = 'fund';
      box.innerHTML = '<details class="fundmore" open><summary>More options</summary><small class="hint">No earlier months yet.</small></details>';
      document.body.append(box);
      try {
        const hint = getComputedStyle(box.querySelector('.hint') as Element);
        expect([hint.marginTop, hint.paddingTop], file).toEqual(['0px', '8px']);
      } finally {
        box.remove();
        style.remove();
      }
    }
  });
});
