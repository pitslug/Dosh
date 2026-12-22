import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// Phone version in the website's budget menu (SPEC 4.44): it forgets the full-site choice and goes to /phone/, and is
// shown only where a phone would be moved (a touch screen of phone width).
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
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

function open() {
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
  server.api = createFixtureApi({ signedIn: true, viewer: 'admin' });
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
  it('on a phone, forgets the full-site choice and goes to /phone/', async () => {
    screenMatches(PHONE_SCREEN_QUERY, '(max-width: 760px)');
    chooseFullSite(localStorage);
    open();
    const menu = await openMenu();
    const link = within(menu).getByRole('link', { name: 'Phone version' });
    expect(link.getAttribute('href')).toBe('/phone/');
    fireEvent.click(link);
    expect(localStorage.getItem(PHONE_SITE_KEY)).toBeNull();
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
