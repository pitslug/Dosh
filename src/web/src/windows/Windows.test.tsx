import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// The Categories, Income and Payees windows (owner, 2 December 2026; mockups/assets/windows.js): opened from the budget
// menu over whatever page of the budget is open, closed only by Done, the X or Escape. The whole app runs against the
// invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { App } = await import('../App');

function Where() {
  const { pathname, search, hash, key } = useLocation();
  return <output data-testid="where" data-key={key}>{pathname + search + hash}</output>;
}
const where = () => screen.getByTestId('where');

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Where /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = () => createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone });
const menuButton = () => screen.findByRole('button', { name: 'Household: budget menu' });
const dialog = (name: string) => screen.getByRole('dialog', { name });

/** Opens the budget menu and chooses one of the three windows. Returns the menu's button, where focus goes back. */
async function openWindow(name: 'Accounts' | 'Categories' | 'Income' | 'Payees') {
  const button = await menuButton();
  fireEvent.click(button);
  const entry = screen.getByRole('button', { name });
  expect(entry.getAttribute('aria-haspopup')).toBe('dialog');
  fireEvent.click(entry);
  await screen.findByRole('dialog', { name });
  return button;
}

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the budget menu', () => {
  it('lists Budget settings and Getting started as links, and Accounts, Categories, Income and Payees as windows', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    fireEvent.click(await menuButton());
    const group = screen.getByRole('group', { name: 'This budget' });
    expect(within(group).getAllByRole('link').map((a) => a.textContent)).toEqual(['Budget settings', 'Getting started']);
    expect(within(group).getAllByRole('button').map((b) => b.textContent)).toEqual(['Accounts', 'Categories', 'Income', 'Payees']);
  });

  for (const [page, url] of [['the budget page', `/b/${FIXTURE_BUDGET_ID}/budget`], ['an account page', `/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]] as const) {
    it(`opens each window over ${page}, which stays where it is: no new address, no history entry`, async () => {
      open(url);
      if (url.endsWith('everyday')) await screen.findByRole('heading', { name: 'Everyday' }); else await screen.findByRole('region', { name: 'Headline figures' });
      const before = where().textContent, key = where().dataset.key;
      for (const name of ['Accounts', 'Categories', 'Income', 'Payees'] as const) {
        await openWindow(name);
        const win = dialog(name);
        expect(win.getAttribute('aria-modal')).toBe('true');
        expect(within(win).getByRole('heading', { name, level: 2 })).toBeTruthy();
        expect(within(win).getByText('Household', { selector: 'p' })).toBeTruthy();
        expect(within(win).getByText('Every change is saved as you make it.')).toBeTruthy();
        expect(where().textContent).toBe(before);
        expect(where().dataset.key).toBe(key);
        fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
        await waitFor(() => expect(screen.queryByRole('dialog', { name })).toBeNull());
      }
    });
  }
});

describe('a window', () => {
  it('puts the focus on its title when it opens, and back on the budget menu when Done closes it', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const back = await openWindow('Income');
    expect(document.activeElement).toBe(within(dialog('Income')).getByRole('heading', { name: 'Income' }));
    fireEvent.click(within(dialog('Income')).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(back);
  });

  it('closes by the X in its corner', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const back = await openWindow('Payees');
    const x = within(dialog('Payees')).getByRole('button', { name: 'Close Payees' });
    expect(x.getAttribute('title')).toBe('Close (Esc)');
    fireEvent.click(x);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(back);
  });

  it('closes by Escape, and the key goes no further', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const back = await openWindow('Categories');
    const seen = vi.fn();
    window.addEventListener('keydown', seen);
    try {
      fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
      expect(seen).not.toHaveBeenCalled();
    } finally {
      window.removeEventListener('keydown', seen);
    }
    expect(document.activeElement).toBe(back);
  });

  it('stays open after a click on the dimmed page, which does not take the focus out of it', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await openWindow('Income');
    const veil = must(dialog('Income').parentElement);
    const title = within(dialog('Income')).getByRole('heading', { name: 'Income' });
    const down = fireEvent.mouseDown(veil);
    fireEvent.click(veil);
    expect(down).toBe(false); // its default, moving the focus, was prevented
    expect(dialog('Income')).toBeTruthy();
    expect(document.activeElement).toBe(title);
  });

  it('keeps Tab inside it, both ways round', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await openWindow('Income');
    const win = dialog('Income');
    const x = within(win).getByRole('button', { name: 'Close Income' });
    const done = within(win).getByRole('button', { name: 'Done' });
    done.focus();
    fireEvent.keyDown(done, { key: 'Tab' });
    expect(document.activeElement).toBe(x);
    fireEvent.keyDown(x, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(done);
  });

  it('with the focus outside it, leaves the browser’s own keys alone (F5, Ctrl+R), still keeping them from the page', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await openWindow('Payees');
    const seen = vi.fn();
    window.addEventListener('keydown', seen);
    try {
      document.body.focus();
      expect(fireEvent.keyDown(document.body, { key: 'F5' })).toBe(true);
      expect(fireEvent.keyDown(document.body, { key: 'r', ctrlKey: true })).toBe(true);
      expect(seen).not.toHaveBeenCalled();
      expect(dialog('Payees')).toBeTruthy();
    } finally {
      window.removeEventListener('keydown', seen);
    }
  });

  it('with the focus somehow outside it, Escape still closes it and other keys reach nothing behind', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await openWindow('Payees');
    const seen = vi.fn();
    window.addEventListener('keydown', seen);
    try {
      document.body.focus();
      fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
      expect(seen).not.toHaveBeenCalled();
      expect(dialog('Payees')).toBeTruthy();
      fireEvent.keyDown(document.body, { key: 'Escape' });
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    } finally {
      window.removeEventListener('keydown', seen);
    }
  });
});

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
