import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// Phone version in the website's budget menu (SPEC 4.44): it chooses the phone version for this browser and goes to /phone/, and is
// shown only on a phone's screen (a touch screen of phone width).
const server = vi.hoisted(() => ({ api: null as unknown as Api, phoneVersion: true }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  // The fixtures hold no phone version; this server says whether it does.
  const api = new Proxy({}, {
    get: (_t, key: string) => key === 'getAuthConfig'
      ? async () => ({ ...(await server.api.getAuthConfig()), phoneVersion: server.phoneVersion })
      : (server.api as unknown as Record<string, unknown>)[key],
  }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { App } = await import('../App');
const { PHONE_SCREEN_QUERY, PHONE_SITE_KEY, chooseFullSite } = await import('../phoneSite');

/** A screen on which only the listed queries match. */
function screenMatches(...queries: string[]) {
  window.matchMedia = ((query: string) => ({
    matches: queries.includes(query), media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}

function open(viewer: 'admin' | 'viewer' = 'admin') {
  server.api = createFixtureApi({ signedIn: true, viewer });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}
async function openMenu() {
  const names = await screen.findAllByRole('button', { name: /budget menu/ });
  fireEvent.click(names[0] as HTMLElement);
  return document.querySelector('.budgetmenu') as HTMLElement;
}

// jsdom does not follow links: stop the page leaving, after React's own handler has run.
const stay = (e: Event) => e.preventDefault();
beforeEach(() => {
  server.phoneVersion = true;
  sessionStorage.clear();
  localStorage.clear();
  document.addEventListener('click', stay);
});
afterEach(() => {
  document.removeEventListener('click', stay);
  cleanup();
  localStorage.clear();
});

describe('Phone version in the budget menu', () => {
  it('on a phone, chooses the phone version for this browser and goes to /phone/', async () => {
    screenMatches(PHONE_SCREEN_QUERY, '(max-width: 760px)');
    chooseFullSite(localStorage);
    open();
    const menu = await openMenu();
    const link = within(menu).getByRole('link', { name: 'Phone version' });
    expect(link.getAttribute('href')).toBe('/phone/');
    fireEvent.click(link);
    expect(localStorage.getItem(PHONE_SITE_KEY)).toBe('phone');
  });

  it('is not offered where the server holds no phone version', async () => {
    screenMatches(PHONE_SCREEN_QUERY, '(max-width: 760px)');
    server.phoneVersion = false;
    open();
    const menu = await openMenu();
    expect(within(menu).getByRole('link', { name: 'Budget settings' })).toBeTruthy();
    expect(within(menu).queryByRole('link', { name: 'Phone version' })).toBeNull();
  });

  it('is offered alone to someone who may only view their one budget, where there would be no menu', async () => {
    screenMatches(PHONE_SCREEN_QUERY, '(max-width: 760px)');
    chooseFullSite(localStorage);
    open('viewer');
    const menu = await openMenu();
    const links = within(menu).getAllByRole('link');
    expect(links.map((l) => l.textContent)).toEqual(['Phone version']);
    expect(within(menu).queryAllByRole('button')).toHaveLength(0);
    fireEvent.click(links[0] as HTMLElement);
    expect(localStorage.getItem(PHONE_SITE_KEY)).toBe('phone');
  });

  it('leaves a viewer with one budget a plain name on a computer', async () => {
    screenMatches();
    open('viewer');
    await waitFor(() => expect(document.querySelector('.budgetname.plain')).not.toBeNull());
    expect(screen.queryAllByRole('button', { name: /budget menu/ })).toHaveLength(0);
  });

  it('is not offered on a narrow window with no touch screen', async () => {
    screenMatches('(max-width: 760px)');
    open();
    const menu = await openMenu();
    expect(within(menu).getByRole('link', { name: 'Budget settings' })).toBeTruthy();
    expect(within(menu).queryByRole('link', { name: 'Phone version' })).toBeNull();
  });

  it('is not offered on a computer', async () => {
    screenMatches();
    open();
    const menu = await openMenu();
    expect(within(menu).getByRole('link', { name: 'Budget settings' })).toBeTruthy();
    expect(within(menu).queryByRole('link', { name: 'Phone version' })).toBeNull();
  });
});
