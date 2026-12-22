import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';

// The dev server on the fixtures has no /phone/ (SPEC 4.44): a phone at the bare address stays on the website there.
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return {
    ...real,
    useFixtures: true,
    api: {
      getAuthConfig: () => Promise.resolve({ appName: 'Household', passwordEnabled: true, oidcEnabled: false, oidcLabel: '', needsSetup: false, oidcIconUrl: null, phoneVersion: true }),
    },
  };
});

const { PhoneMove } = await import('./PhoneMove');

afterEach(() => { cleanup(); });

describe('on the fixtures', () => {
  it('never moves a phone to /phone/', async () => {
    window.matchMedia = ((query: string) => ({
      matches: true, media: query, onchange: null,
      addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
    })) as unknown as typeof window.matchMedia;
    window.history.replaceState(null, '', '/');
    const leave = vi.fn();
    const qc = new QueryClient();
    render(<QueryClientProvider client={qc}><PhoneMove leave={leave}><p>The website</p></PhoneMove></QueryClientProvider>);
    expect(await screen.findByText('The website')).toBeTruthy();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(leave).not.toHaveBeenCalled();
  });
});
