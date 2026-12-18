import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { notifyManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';
import type { AccountOrderRequest } from '../api/types';

// The Accounts window (docs/SPEC.md 4.32; owner, 17 December 2026; mockups/assets/windows.js): open accounts under the side
// panel's group headings with ↑, ↓ and Edit…, closed accounts last with Edit… only, and Add account. ↑ and ↓ save at once
// with one PUT /accounts/order. The whole app runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { App } = await import('../App');
const { ApiError } = await import('../api/api');

const CHANGED = 'Something changed while this order was saving. Try again.';
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const win = () => within(screen.getByRole('dialog', { name: 'Accounts' }));
const group = (name: string) => within(win().getByRole('group', { name }));
const names = (name: string) => [...screen.getByRole('dialog', { name: 'Accounts' }).querySelectorAll(`[role="group"][aria-label="${name}"] li .mname`)].map((n) => n.textContent);

async function accountsWindow(path = `/b/${FIXTURE_BUDGET_ID}/budget`) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[path]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
  fireEvent.click(screen.getByRole('button', { name: 'Accounts' }));
  await win().findByRole('group', { name: 'Cash' });
}
/** Holds the next order's answer until released; the write lands after. */
function holdOrder() {
  const b = home();
  const real = b.orderAccounts.bind(b);
  const sent: AccountOrderRequest[] = [];
  let release!: () => void;
  const spy = vi.spyOn(b, 'orderAccounts').mockImplementation(async (body) => {
    sent.push(body);
    await new Promise<void>((r) => { release = r; });
    return real(body);
  });
  return { spy, sent, release: () => release() };
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone }); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the Accounts window', () => {
  it('opens from the budget menu’s Accounts entry, the first of its windows', async () => {
    await accountsWindow();
    expect(win().getByRole('heading', { name: 'Accounts', level: 2 })).toBeTruthy();
  });

  it('lists open accounts under the side panel’s groups in its order, and closed accounts last with Edit… only', async () => {
    await accountsWindow();
    const groups = [...screen.getByRole('dialog', { name: 'Accounts' }).querySelectorAll('[role="group"]')].map((g) => g.getAttribute('aria-label'));
    expect(groups).toEqual(['Cash', 'Credit cards', 'Loans', 'Tracking', 'Closed']);
    expect(names('Cash')).toEqual(['Everyday', 'Bills account', 'Offset']);
    expect(names('Closed')).toEqual(['Old savings']);
    expect(group('Closed').queryByRole('button', { name: 'Move Old savings up' })).toBeNull();
    expect(group('Closed').queryByRole('button', { name: 'Move Old savings down' })).toBeNull();
    expect(group('Closed').getByRole('button', { name: 'Edit Old savings' })).toBeTruthy();
  });

  it('sends one write per press, the group’s open accounts in their new order, and shows it', async () => {
    const order = vi.spyOn(home(), 'orderAccounts');
    await accountsWindow();

    fireEvent.click(group('Cash').getByRole('button', { name: 'Move Everyday down' }));

    await waitFor(() => expect(names('Cash')).toEqual(['Bills account', 'Everyday', 'Offset']));
    expect(order).toHaveBeenCalledTimes(1);
    expect(order).toHaveBeenCalledWith({ group: 'cash', ids: ['bills', 'everyday', 'offset'], from: ['everyday', 'bills', 'offset'] });
  });

  it('is aria-disabled at either end, never disabled, and a press there sends nothing', async () => {
    const order = vi.spyOn(home(), 'orderAccounts');
    await accountsWindow();
    const first = group('Cash').getByRole('button', { name: 'Move Everyday up' });
    const last = group('Cash').getByRole('button', { name: 'Move Offset down' });
    for (const b of [first, last]) {
      expect(b.getAttribute('aria-disabled')).toBe('true');
      expect(b.hasAttribute('disabled')).toBe(false);
    }
    first.focus();
    fireEvent.click(first);
    fireEvent.click(last);
    expect(document.activeElement).toBe(first);
    expect(order).not.toHaveBeenCalled();
  });

  it('keeps the focus on a button that moves its account to the top', async () => {
    await accountsWindow();
    const up = group('Cash').getByRole('button', { name: 'Move Bills account up' });
    up.focus();
    fireEvent.click(up);
    await waitFor(() => expect(group('Cash').getByRole('button', { name: 'Move Bills account up' }).getAttribute('aria-disabled')).toBe('true'));
    expect(document.activeElement).toBe(group('Cash').getByRole('button', { name: 'Move Bills account up' }));
  });

  it('does nothing while an order is on its way, until the accounts are read again', async () => {
    const held = holdOrder();
    await accountsWindow();
    const down = group('Cash').getByRole('button', { name: 'Move Everyday down' });
    down.focus();

    fireEvent.click(down);
    await waitFor(() => expect(held.sent).toHaveLength(1));
    try {
      for (const name of ['Move Everyday down', 'Move Bills account up', 'Move Super, Alex down']) {
        const b = win().getByRole('button', { name });
        expect(b.getAttribute('aria-disabled')).toBe('true');
        fireEvent.click(b);
      }
      expect(held.spy).toHaveBeenCalledTimes(1);
    } finally {
      held.release();
    }
    await waitFor(() => expect(group('Cash').getByRole('button', { name: 'Move Everyday down' }).getAttribute('aria-disabled')).toBeNull());
    expect(document.activeElement).toBe(group('Cash').getByRole('button', { name: 'Move Everyday down' }));
    expect(held.sent).toEqual([{ group: 'cash', ids: ['bills', 'everyday', 'offset'], from: ['everyday', 'bills', 'offset'] }]);
  });

  it('ignores a held key’s repeat, on ↑ and ↓, Edit… and Add account', async () => {
    const order = vi.spyOn(home(), 'orderAccounts');
    await accountsWindow();
    for (const name of ['Move Everyday down', 'Edit Everyday', 'Add account']) {
      const b = win().getByRole('button', { name });
      expect(fireEvent.keyDown(b, { key: 'Enter', repeat: true })).toBe(false);
      expect(fireEvent.keyDown(b, { key: ' ', repeat: true })).toBe(false);
    }
    expect(order).not.toHaveBeenCalled();
  });

  it('shows a refusal on the row in the server’s words and reads the accounts again', async () => {
    vi.spyOn(home(), 'orderAccounts').mockRejectedValueOnce(new ApiError(409, CHANGED, null, 'order_changed'));
    const list = vi.spyOn(home(), 'listAccounts');
    await accountsWindow();
    const reads = list.mock.calls.length;

    fireEvent.click(group('Cash').getByRole('button', { name: 'Move Bills account up' }));

    const row = must(group('Cash').getByText('Bills account').closest('li'));
    expect((await within(row).findByRole('alert')).textContent).toBe(CHANGED);
    await waitFor(() => expect(list.mock.calls.length).toBeGreaterThan(reads));
  });

  it('Edit… opens the account’s dialog over the window, with no Order line; closing it gives the focus back to Edit…', async () => {
    await accountsWindow();
    const edit = group('Cash').getByRole('button', { name: 'Edit Bills account' });
    fireEvent.click(edit);
    const dialog = await screen.findByRole('dialog', { name: 'Edit Bills account' });
    expect(within(dialog).queryByText(/^Order/)).toBeNull();
    expect(within(dialog).queryByRole('button', { name: /^Move / })).toBeNull();

    // Escape in the dialog closes the dialog alone: the window stays open.
    fireEvent.keyDown(within(dialog).getByLabelText('Name'), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Edit Bills account' })).toBeNull());
    expect(screen.getByRole('dialog', { name: 'Accounts' })).toBeTruthy();
    expect(document.activeElement).toBe(group('Cash').getByRole('button', { name: 'Edit Bills account' }));
  });

  it('draws the account dialog over the window: its veil comes after the window’s in the document', async () => {
    await accountsWindow();
    fireEvent.click(group('Cash').getByRole('button', { name: 'Edit Bills account' }));
    await screen.findByRole('dialog', { name: 'Edit Bills account' });
    const winVeil = must(document.querySelector('.winveil'));
    const veil = must(document.querySelector('.veil'));
    expect(winVeil.compareDocumentPosition(veil) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('while the dialog is open over the window, a key with the focus on nothing belongs to the dialog, never the window', async () => {
    await accountsWindow();
    fireEvent.click(group('Cash').getByRole('button', { name: 'Edit Bills account' }));
    await screen.findByRole('dialog', { name: 'Edit Bills account' });
    // A click on the dialog's plain text leaves the focus on nothing (jsdom does not blur on mousedown).
    document.body.focus();
    fireEvent.keyDown(document.body, { key: 'Escape' });
    fireEvent.keyDown(document.body, { key: 'a' });
    expect(screen.getByRole('dialog', { name: 'Accounts' })).toBeTruthy();
    expect(screen.getByRole('dialog', { name: 'Edit Bills account' })).toBeTruthy();
    expect(document.activeElement).not.toBe(win().getByRole('heading', { name: 'Accounts' }));
  });

  it('still treats a key in a dialog drawn before the window as outside it', async () => {
    await accountsWindow();
    const under = document.createElement('div');
    under.setAttribute('role', 'dialog');
    under.setAttribute('aria-modal', 'true');
    const box = document.createElement('input');
    under.appendChild(box);
    document.body.prepend(under);
    try {
      box.focus();
      fireEvent.keyDown(box, { key: 'Escape' });
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Accounts' })).toBeNull());
    } finally {
      under.remove();
    }
  });

  it('gives the focus to the account’s Edit… in its new place after the dialog closes or reopens it', async () => {
    await accountsWindow();
    fireEvent.click(group('Closed').getByRole('button', { name: 'Edit Old savings' }));
    let dialog = await screen.findByRole('dialog', { name: 'Edit Old savings' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Reopen account' }));
    await waitFor(() => expect(document.activeElement).toBe(group('Cash').getByRole('button', { name: 'Edit Old savings' })));

    fireEvent.click(group('Cash').getByRole('button', { name: 'Edit Old savings' }));
    dialog = await screen.findByRole('dialog', { name: 'Edit Old savings' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Close account' }));
    await waitFor(() => expect(document.activeElement).toBe(group('Closed').getByRole('button', { name: 'Edit Old savings' })));
  });

  it('on an account page, a close from the dialog gives the focus to Edit… in the window, never the page heading behind it', async () => {
    // Readers told at once, so the window has drawn the account in its new place, and the old Edit… is gone, before the
    // dialog closes: the frame then finds the focus on nothing, where it would otherwise fall back to the page's heading.
    notifyManager.setScheduler((cb) => cb());
    try {
      await accountsWindow(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
      await screen.findByRole('heading', { name: 'Everyday', level: 1 });
      fireEvent.click(group('Closed').getByRole('button', { name: 'Edit Old savings' }));
      const dialog = await screen.findByRole('dialog', { name: 'Edit Old savings' });
      fireEvent.click(within(dialog).getByRole('button', { name: 'Reopen account' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Edit Old savings' })).toBeNull());
      await waitFor(() => expect(document.activeElement).toBe(group('Cash').getByRole('button', { name: 'Edit Old savings' })));
    } finally {
      notifyManager.setScheduler((cb) => setTimeout(cb, 0));
    }
  });

  it('shows a change saved in the dialog once the accounts are read again', async () => {
    await accountsWindow();
    fireEvent.click(group('Cash').getByRole('button', { name: 'Edit Bills account' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Bills account' });
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'House bills' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(names('Cash')).toContain('House bills'));
    // The list can redraw before the dialog has closed and handed the focus back: wait for the focus too (CI, 18 December 2026).
    await waitFor(() => expect(document.activeElement).toBe(group('Cash').getByRole('button', { name: 'Edit House bills' })));
  });

  it('the fixture answers as the server: a list that is not the group, or an order from a stale list, is 409; no list as seen is 400', async () => {
    const b = home();
    const cash = ['everyday', 'bills', 'offset'];
    await expect(b.orderAccounts({ group: 'cash', ids: ['everyday', 'bills'], from: cash })).rejects.toMatchObject({ status: 409, code: 'order_changed', message: CHANGED });
    await expect(b.orderAccounts({ group: 'cash', ids: ['bills', 'everyday', 'offset'], from: ['bills', 'everyday', 'offset'] }))
      .rejects.toMatchObject({ status: 409, code: 'order_changed' });
    await expect(b.orderAccounts({ group: 'cash', ids: cash } as unknown as AccountOrderRequest)).rejects.toMatchObject({ status: 400 });
    await expect(b.orderAccounts({ group: 'savings' as AccountOrderRequest['group'], ids: cash, from: cash })).rejects.toMatchObject({
      status: 400, message: 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.' });
    await expect(b.orderAccounts({ group: 'cash', ids: ['bills', 'everyday', 'offset'], from: cash })).resolves.toBeUndefined();
  });

  it('puts Add account at the top, above the first group, never below the list (owner, 17 December 2026)', async () => {
    await accountsWindow();
    const add = win().getByRole('button', { name: 'Add account' });
    const first = must(screen.getByRole('dialog', { name: 'Accounts' }).querySelector('[role="group"]'));
    expect(add.compareDocumentPosition(first) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('Add account opens the new-account dialog, and closing it gives the focus back', async () => {
    await accountsWindow();
    const add = win().getByRole('button', { name: 'Add account' });
    fireEvent.click(add);
    const dialog = await screen.findByRole('dialog', { name: 'Add an account' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Add an account' })).toBeNull());
    expect(screen.getByRole('dialog', { name: 'Accounts' })).toBeTruthy();
    expect(document.activeElement).toBe(win().getByRole('button', { name: 'Add account' }));
  });
});

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
