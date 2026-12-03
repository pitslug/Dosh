/// <reference types="vitest/config" />
import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import { fileURLToPath } from 'node:url';

// Anchored to this project's own folder, so a checkout whose parent path happens to contain the same words is not caught.
const FIXTURES_DIR = fileURLToPath(new URL('./src/api/fixtures/', import.meta.url)).replace(/\\/g, '/');

/**
 * Fails a production build when any code from the fixtures reaches the output: a module under src/api/fixtures/, or a
 * module reached only through one, rendered into any chunk (a dynamic import's chunk included). A module counts as
 * production code only if an entry reaches it, by static or dynamic imports, without passing through a fixture module;
 * everything else in the graph is fixture-only, so helper modules that import each other and are reached only from the
 * fixtures are caught too. It reads the build's own module graph, so it needs no word list;
 * `scripts/check-no-fixtures.mjs` (MARKERS) stays as a second guard. `src/api/index.ts` imports the fixtures statically,
 * so they are in the graph; only code that survives tree-shaking counts, which is what ships.
 */
function noFixturesInBuild(): Plugin {
  return {
    name: 'no-fixtures-in-build',
    apply: 'build',
    generateBundle(_options, bundle) {
      const norm = (id: string) => id.replace(/\\/g, '/');
      const isFixture = (id: string) => norm(id).startsWith(FIXTURES_DIR);
      const ids = Array.from(this.getModuleIds());
      // Reachable from an entry without entering the fixtures.
      const production = new Set<string>();
      const queue = ids.filter((id) => this.getModuleInfo(id)?.isEntry && !isFixture(id));
      for (let id = queue.pop(); id !== undefined; id = queue.pop()) {
        if (production.has(id)) continue;
        production.add(id);
        const info = this.getModuleInfo(id);
        for (const next of [...(info?.importedIds ?? []), ...(info?.dynamicallyImportedIds ?? [])]) {
          if (!production.has(next) && !isFixture(next)) queue.push(next);
        }
      }
      const fixtureOnly = new Set(ids.filter((id) => !production.has(id)));
      const found: string[] = [];
      for (const chunk of Object.values(bundle)) {
        if (chunk.type !== 'chunk') continue;
        for (const [id, m] of Object.entries(chunk.modules)) {
          if (fixtureOnly.has(id) && m.renderedLength > 0) found.push(`${chunk.fileName}: ${norm(id)} (${m.renderedLength} bytes)`);
        }
      }
      if (found.length) this.error('Fixture code reached the production build:\n' + found.join('\n'));
    },
  };
}

// `vite --mode fixtures` (npm run dev:fixtures) runs the client against the
// in-memory fixtures instead of the API. Setting VITE_USE_FIXTURES=true in the
// environment does the same in any mode.
export default defineConfig(({ mode, command }) => {
  if (mode === 'fixtures') process.env.VITE_USE_FIXTURES = 'true';
  // Fixtures are invented data with no sign-in: a build that includes them must never ship.
  if (command === 'build' && process.env.VITE_USE_FIXTURES === 'true') {
    throw new Error('Refusing to build with VITE_USE_FIXTURES=true: fixtures are for development only.');
  }
  return {
    plugins: [react(), noFixturesInBuild()],
    server: {
      port: 5173,
      // API_PROXY points the dev server at an API on another port; the default is the documented 5080.
      proxy: { '/api': process.env.API_PROXY ?? 'http://localhost:5080' },
    },
    build: { outDir: 'dist', emptyOutDir: true },
    test: {
      environment: 'jsdom',
      include: ['src/**/*.test.{ts,tsx}'],
      setupFiles: ['src/testSetup.ts'],
      restoreMocks: true,
    },
  };
});
