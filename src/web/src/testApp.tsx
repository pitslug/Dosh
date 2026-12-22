import type { ReactNode } from 'react';
import { render } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from './App';

/**
 * Opens the whole app at an address, for a test. `beside` is drawn in the same router, such as a probe that shows the
 * address. Queries are stale at once and never retried; a test of a rule that rests on production's stale time makes its
 * own client (AGENTS.md).
 */
export function openApp(path: string, beside?: ReactNode): QueryClient {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[path]}><App />{beside}</MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
