/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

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
    plugins: [react()],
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
