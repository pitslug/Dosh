import { describe, expect, it } from 'vitest';

/**
 * Fixtures stay out of production builds (AGENTS.md): only `src/api/index.ts` (behind `useFixtures`) and the dev preview's
 * dynamic import reach `src/api/fixtures`. Any other static import would pull invented data into the client.
 */
type Fs = { readFileSync(path: string, encoding: string): string; readdirSync(path: string, o: { withFileTypes: true }): { name: string; isDirectory(): boolean }[] };

async function sources(): Promise<{ path: string; text: string }[]> {
  // Node's types are not in the client's build, hence the casts.
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as Fs;
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  const out: { path: string; text: string }[] = [];
  const walk = (dir: string, rel: string) => {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      const path = `${rel}/${e.name}`;
      if (e.isDirectory()) { if (path !== 'src/api/fixtures') walk(`${dir}/${e.name}`, path); continue; }
      if (!/\.(ts|tsx)$/.test(e.name) || /\.test\.tsx?$/.test(e.name)) continue;
      out.push({ path, text: fs.readFileSync(`${dir}/${e.name}`, 'utf8') });
    }
  };
  walk(`${cwd}/src`, 'src');
  return out;
}

const ALLOWED = ['src/api/index.ts', 'src/dev/preview.tsx', 'src/dev/FixturePreview.tsx'];

describe('imports of the fixtures', () => {
  it('come only from src/api/index.ts and the dev preview', async () => {
    const files = await sources();
    expect(files.length).toBeGreaterThan(50);
    const offending = files.filter((f) => !ALLOWED.includes(f.path)
      && /(?:from\s+|import\(\s*)['"](?:[^'"]*\/)?fixtures(?:\/[^'"]*)?['"]/.test(f.text));
    expect(offending.map((f) => f.path)).toEqual([]);
  });
});
