/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// `vite --mode fixtures` (npm run dev:fixtures) runs the client against the
// in-memory fixtures instead of the API. Setting VITE_USE_FIXTURES=true in the
// environment does the same in any mode.
export default defineConfig(({ mode }) => {
  if (mode === 'fixtures') process.env.VITE_USE_FIXTURES = 'true';
  return {
    plugins: [react()],
    server: {
      port: 5173,
      proxy: { '/api': 'http://localhost:5080' },
    },
    build: { outDir: 'dist', emptyOutDir: true },
    test: {
      environment: 'jsdom',
      include: ['src/**/*.test.{ts,tsx}'],
      restoreMocks: true,
    },
  };
});
