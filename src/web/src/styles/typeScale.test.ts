import { describe, expect, it } from 'vitest';

// Text sizes go through one dial, --type-scale (owner, 13 December 2026: smaller
// text by default, spacing unchanged). Node's types are not in the client's build,
// hence the casts.
type Fs = { readFileSync(path: string, encoding: string): string; readdirSync(path: string): string[] };

async function read(paths: string[] | 'all'): Promise<{ path: string; css: string }[]> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as Fs;
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  // Everything that can set a text size: the app's sheets, and every mock-up page, sheet and script.
  // The one exception is the privacy notice, which the server serves on its own, without the dial.
  const mockups = (dir: string): string[] => fs.readdirSync(`${cwd}/../../${dir}`)
    .filter((f) => /\.(html|css|js)$/.test(f) && f !== 'privacy.html').map((f) => `../../${dir}/${f}`);
  const list = paths === 'all'
    ? [...fs.readdirSync(`${cwd}/src/styles`).filter((f) => f.endsWith('.css')).map((f) => `src/styles/${f}`),
      ...mockups('mockups'), ...mockups('mockups/assets')]
    : paths;
  return list.map((p) => ({ path: p, css: fs.readFileSync(`${cwd}/${p}`, 'utf8') }));
}

const MAIN = ['src/styles/tokens-and-layout.css', '../../mockups/assets/dosh.css'];
const ALL = 'all' as const;

// The smallest text the dial may give, and the dial's setting.
const FLOOR = 10.5;
const SCALE = 0.9;

const SCALED = /^calc\((\d+(?:\.\d+)?)px \* var\(--type-scale\)\)$/;
const FLOORED = /^max\((\d+(?:\.\d+)?)px, calc\((\d+(?:\.\d+)?)px \* var\(--type-scale\)\)\)$/;
// A size that follows its container's width between two px sizes (owner, 15 December 2026: Unallocated shrinks as
// the window does); the dial scales both ends, and the smaller end stays at or above the floor.
const FLUID = /^calc\(clamp\((\d+(?:\.\d+)?)px, (\d+(?:\.\d+)?)cqi, (\d+(?:\.\d+)?)px\) \* var\(--type-scale\)\)$/;

/** Every px size named by a font or font-size declaration, as written. */
function sizes(css: string): string[] {
  const found: string[] = [];
  for (const m of css.matchAll(/(?<![\w-])font(?:-size)?\s*:\s*([^;}]+)/g)) {
    const value = (m[1] ?? '').trim();
    if (value === 'inherit') continue;
    // A size is either the whole value (font-size) or the token after an optional weight (font).
    const size = /^(?:\d{3} )?(max\([\d.]+px, calc\([^)]*\)\)\)|calc\([^)]*\)\)|[\d.]+px)/.exec(value);
    found.push(size?.[1] ?? value);
  }
  return found;
}

describe('text sizes', () => {
  it('all go through --type-scale: no font size in the app, its additions or the mock-up is a bare pixel figure', async () => {
    for (const { path, css } of await read(ALL)) {
      const bare = sizes(css).filter((s) => !SCALED.test(s) && !FLOORED.test(s) && !FLUID.test(s));
      expect(bare, path).toEqual([]);
    }
  });

  it('set the dial to 0.9 in the app and the mock-up alike', async () => {
    for (const { path, css } of await read(MAIN)) {
      expect(/:root \{[^}]*--type-scale: \.9;/.test(css), path).toBe(true);
    }
  });

  it('never fall below the floor: a size the dial would take under 10.5 px is held at 10.5 (or at its own size, if that was smaller), and only those are', async () => {
    for (const { path, css } of await read(ALL)) {
      for (const s of sizes(css)) {
        const floored = FLOORED.exec(s);
        const scaled = SCALED.exec(s);
        if (floored) {
          const [held, size] = [Number(floored[1]), Number(floored[2])];
          expect(size * SCALE < FLOOR, `${path}: ${s}`).toBe(true);
          expect(held, `${path}: ${s}`).toBe(Math.min(size, FLOOR));
        }
        if (scaled) expect(Number(scaled[1]) * SCALE >= FLOOR, `${path}: ${s}`).toBe(true);
        const fluid = FLUID.exec(s);
        if (fluid) {
          const [least, most] = [Number(fluid[1]), Number(fluid[3])];
          expect(least * SCALE >= FLOOR && least < most, `${path}: ${s}`).toBe(true);
        }
      }
    }
  });
});

describe('the page code', () => {
  it('sets no text size of its own, by fontSize or a font shorthand, so the dial reaches every word', () => {
    const sources = import.meta.glob<string>(['../**/*.{ts,tsx}', '!../**/*.test.{ts,tsx}'], { query: '?raw', import: 'default', eager: true });
    const setsSize = /\bfontSize\b|\bfont\s*:\s*['"`]|\.style\.font\b/;
    const offenders = Object.entries(sources).filter(([, text]) => setsSize.test(text)).map(([file]) => file);
    expect(offenders).toEqual([]);
  });
});
