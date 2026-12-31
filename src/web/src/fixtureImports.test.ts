import { describe, expect, it } from 'vitest';

/**
 * Fixtures stay out of production builds (AGENTS.md): only `src/api/index.ts` (behind `useFixtures`) and the dev preview's
 * dynamic import reach `src/api/fixtures`. Any other import, a bare side-effect one included, would pull invented data
 * into the client. The sources are read through Vite's glob, relative to this file, so the working directory plays no part.
 */
const sources = import.meta.glob<string>(['./**/*.{ts,tsx}', '!./**/*.test.{ts,tsx}', '!./api/fixtures/**'], { query: '?raw', import: 'default', eager: true });

// The web tests' set-up reads the fixtures' day; nothing but a test may import it (below).
const ALLOWED = ['./api/index.ts', './dev/preview.tsx', './dev/FixturePreview.tsx', './testSetup.ts'];
const IMPORTS_FIXTURES = /(?:from\s+|import\s*\(\s*|import\s+)['"](?:[^'"]*\/)?fixtures(?:\/[^'"]*)?['"]/;

/** The web tests' own set-up (`testApi.ts`, `testApp.tsx`, `testLists.ts`, `testSetup.ts`), which brings the testing library with it. */
const IMPORTS_TEST_HELPERS = /(?:from\s+|import\s*\(\s*|import\s+)['"](?:[^'"]*\/)?(?:testApi|testApp|testLists|testSetup)['"]/;

describe('imports of the test set-up', () => {
  it('come from tests alone, so none of it is ever sent to a browser', () => {
    expect(Object.entries(sources).filter(([, text]) => IMPORTS_TEST_HELPERS.test(text)).map(([path]) => path)).toEqual([]);
    expect(IMPORTS_TEST_HELPERS.test("import { openApp } from '../../testApp';")).toBe(true);
  });
});

describe('imports of the fixtures', () => {
  it('come only from src/api/index.ts and the dev preview', () => {
    const files = Object.entries(sources);
    expect(files.length).toBeGreaterThan(50);
    expect(files.filter(([path, text]) => !ALLOWED.includes(path) && IMPORTS_FIXTURES.test(text)).map(([path]) => path)).toEqual([]);
  });

  it('catches a bare side-effect import as well as a named or dynamic one', () => {
    for (const line of ["import './api/fixtures';", "import { x } from '../api/fixtures/seed';", "await import('./fixtures');"]) {
      expect(IMPORTS_FIXTURES.test(line), line).toBe(true);
    }
    expect(IMPORTS_FIXTURES.test("import { x } from './fixturesHelper';")).toBe(false);
  });
});
