import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// "This device" in Settings (SPEC 4.44): App or Web, for a browser whose screen was judged wrongly.
const server = vi.hoisted(() => ({ api: null as unknown as Api, phoneVersion: true }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  // The fixtures hold no phone version; this server says whether it does.
  const api = new Proxy({}, {
    get: (_t, key: string) => key === 'getAuthConfig'
      ? async () => ({ ...(await server.api.getAuthConfig()), phoneVersion: server.phoneVersion })
      : (server.api as unknown as Record<string, unknown>)[key],
  }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi } = await import('../../api/fixtures');
const { ToastProvider } = await import('../../ui/Toast');
const { UndoProvider } = await import('../../shell/UndoProvider');
const { SettingsPage } = await import('./SettingsPage');
const { DeviceSwitch } = await import('./DeviceSwitch');
const { PHONE_SITE_KEY } = await import('../../phoneSite');

function draw(what: JSX.Element) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={['/settings']}><Routes><Route path="/settings" element={what} /></Routes></MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
  return qc;
}
const button = (group: HTMLElement, name: string) => within(group).getByRole('button', { name });

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  server.phoneVersion = true;
  server.api = createFixtureApi({ signedIn: true, viewer: 'admin' });
});
afterEach(() => { cleanup(); localStorage.clear(); });

describe('This device in Settings', () => {
  it.each(['admin', 'member'] as const)('is there for a person signed in as %s, on a wide screen, with Web pressed', async (viewer) => {
    server.api = createFixtureApi({ signedIn: true, viewer });
    draw(<SettingsPage />);
    const group = await screen.findByRole('group', { name: 'This device' });
    expect(button(group, 'Web').getAttribute('aria-pressed')).toBe('true');
    expect(button(group, 'App').getAttribute('aria-pressed')).toBe('false');
    expect(localStorage.getItem(PHONE_SITE_KEY)).toBeNull();
  });

  it('is not there where the server holds no phone version (the Windows app)', async () => {
    server.phoneVersion = false;
    const qc = draw(<SettingsPage />);
    expect(await screen.findByRole('navigation', { name: 'Settings sections' })).toBeTruthy();
    await waitFor(() => expect(qc.getQueryData(['auth-config'])).toBeTruthy());
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(screen.queryByRole('group', { name: 'This device' })).toBeNull();
  });

  it('App is remembered by this browser before the phone version opens', async () => {
    const kept: (string | null)[] = [];
    const leave = vi.fn(() => { kept.push(localStorage.getItem(PHONE_SITE_KEY)); });
    draw(<DeviceSwitch leave={leave} />);
    fireEvent.click(button(await screen.findByRole('group', { name: 'This device' }), 'App'));
    expect(leave).toHaveBeenCalledExactlyOnceWith('/phone/');
    expect(kept).toEqual(['phone']);
  });

  it('Web keeps this browser on the website, and stays where it is', async () => {
    const leave = vi.fn();
    draw(<DeviceSwitch leave={leave} />);
    fireEvent.click(button(await screen.findByRole('group', { name: 'This device' }), 'Web'));
    expect(localStorage.getItem(PHONE_SITE_KEY)).toBe('full');
    expect(leave).not.toHaveBeenCalled();
    expect(await screen.findByText('This browser stays on the website.')).toBeTruthy();
  });

  it('App still opens in a browser that will not open its storage', async () => {
    const leave = vi.fn();
    draw(<DeviceSwitch leave={leave} />);
    const app = button(await screen.findByRole('group', { name: 'This device' }), 'App');
    const storage = vi.spyOn(window, 'localStorage', 'get').mockImplementation(() => { throw new Error('storage off'); });
    try {
      fireEvent.click(app);
      expect(leave).toHaveBeenCalledExactlyOnceWith('/phone/');
    } finally { storage.mockRestore(); }
  });
});
