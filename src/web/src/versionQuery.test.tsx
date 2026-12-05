import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { cleanup, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';

// The running version (SPEC 4.16) is read once and kept for the life of the page.
const getVersion = vi.hoisted(() => vi.fn(async () => ({ version: '1.2.4-dev.3+abc1234' })));
vi.mock('./api', async (importOriginal) => ({ ...(await importOriginal<typeof import('./api')>()), api: { getVersion } }));

const { keys, useVersion } = await import('./queries');

afterEach(() => { cleanup(); getVersion.mockClear(); });

describe('the version query', () => {
  it('keeps the version after every reader has gone, and never reads it again', async () => {
    // The client's own default drops unused data after five minutes; only the query's own lifetime can keep it longer.
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>;

    const first = renderHook(() => useVersion(), { wrapper });
    await waitFor(() => expect(first.result.current.data).toEqual({ version: '1.2.4-dev.3+abc1234' }));
    vi.useFakeTimers();
    try {
      first.unmount();
      await vi.advanceTimersByTimeAsync(24 * 60 * 60 * 1000);
    } finally {
      vi.useRealTimers();
    }
    expect(qc.getQueryData(keys.version)).toEqual({ version: '1.2.4-dev.3+abc1234' });

    const second = renderHook(() => useVersion(), { wrapper });
    expect(second.result.current.data).toEqual({ version: '1.2.4-dev.3+abc1234' });
    expect(qc.isFetching()).toBe(0);
    expect(getVersion).toHaveBeenCalledOnce();
  });
});
