import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The whole app against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const todoBanner = async () => {
  const el = await waitFor(() => {
    const found = document.querySelector('.todo');
    if (!found) throw new Error('no to-do banner yet');
    return found as HTMLElement;
  });
  return el;
};
const registerRows = () => [...document.querySelectorAll('table tbody tr')].map((r) => r.textContent ?? '');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });

/**
 * A transfer from a cash account to a loan with no category. The server refuses that shape from hand entry; it arrives
 * only from an import, as a row brought across with no category, so the invented server is seeded with it that way.
 */
const withImportedLoanTransfer = (loanLegWaiting = false) => {
  server.api = createFixtureApi({
    signedIn: true,
    importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -40000, otherNeedsApproval: loanLegWaiting }],
  });
};
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the register\'s to-do banner and filter', () => {
  it('count and show a transfer with a loan that the server says needs a category, on the cash side', async () => {
    withImportedLoanTransfer();
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/bills`);

    const todo = await todoBanner();
    // At the top of the page, right above the toolbar (owner, 11 December 2026), not over the list.
    expect(todo.closest('.acct-head')).not.toBeNull();
    expect(todo.nextElementSibling?.classList.contains('toolrow')).toBe(true);
    expect(todo.textContent).toContain('1 to categorise');
    expect(todo.textContent).not.toContain('to approve');
    fireEvent.click(within(todo).getByRole('button', { name: 'Show only these' }));
    await waitFor(() => expect(registerRows().filter((r) => r.includes('Payment to Home loan'))).toHaveLength(1));
    expect(registerRows().some((r) => r.includes('Starting balance'))).toBe(false);
  });

  it('ask for the category on the loan side too, but count the transfer to categorise once, and the side panel dot agrees', async () => {
    // The loan leg waits for approval, as an import leaves it. Each leg asks for the category; the figures count the
    // transfer once, on its cash leg (owner, 3 December 2026).
    withImportedLoanTransfer(true);
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/mortgage`);

    expect(await screen.findByRole('combobox', { name: /^Category for Payment from Bills account/ })).toBeTruthy();
    // A tick gives a loan payment its payment category (review A2, tickGivesCategory), so the row only asks for the tick.
    expect(screen.getByText('From the bank. Tick to approve.')).toBeTruthy();
    const todo = await todoBanner();
    expect(todo.textContent).toContain('1 to approve');
    expect(todo.textContent).not.toContain('to categorise');
    expect(await screen.findByRole('link', { name: 'Home loan', description: '1 transaction to approve or categorise Right-click, long-press or press Shift+F10 to edit the account' })).toBeTruthy();
    expect(await screen.findByRole('link', { name: 'Bills account', description: '1 transaction to approve or categorise Right-click, long-press or press Shift+F10 to edit the account' })).toBeTruthy();
  });

  it('count the transfer once on the loan side when its loan leg is not waiting', async () => {
    withImportedLoanTransfer();
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/mortgage`);

    expect(await screen.findByRole('combobox', { name: /^Category for Payment from Bills account/ })).toBeTruthy();
    expect(document.querySelector('.todo')?.textContent ?? '').not.toContain('to categorise');
    // Nothing waits: the link's only description is how to reach its menu.
    expect(screen.getByRole('link', { name: 'Home loan', description: 'Right-click, long-press or press Shift+F10 to edit the account' })).toBeTruthy();
  });
});

describe('a loan\'s register', () => {
  const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
  const startAdding = async (payee: string) => {
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    type(await screen.findByRole('combobox', { name: /^Payee, new transaction/ }), payee);
  };

  it('asks for no category on a plain row with none, as the server says, and saves a typed row without one', async () => {
    await server.api.forBudget(FIXTURE_BUDGET_ID).createTransaction({ accountId: 'mortgage', date: '2026-12-02', amountCents: -181000, payeeName: 'Interest added' });
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/mortgage`);

    await waitFor(() => expect(registerRows().some((r) => r.includes('Interest added'))).toBe(true));
    expect(screen.queryByRole('combobox', { name: /^Category for Interest added/ })).toBeNull();
    expect(document.querySelector('.todo')?.textContent ?? '').not.toContain('to categorise');

    await startAdding('Family gift');
    type(screen.getByRole('textbox', { name: /^Amount in, new transaction/ }), '25000');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(registerRows().some((r) => r.includes('Family gift'))).toBe(true));
    expect(screen.queryByRole('alert')).toBeNull();
    const saved = (await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('mortgage', {})).transactions.find((t) => t.payeeName === 'Family gift');
    expect(saved).toMatchObject({ categoryId: null, needsCategory: false, needsAttention: false, amountCents: 2500000 });
  });

  it('still refuses an emptied Payee box on a transfer, so the transfer is never turned into a plain row', async () => {
    const budget = server.api.forBudget(FIXTURE_BUDGET_ID);
    await budget.createTransaction({ accountId: 'bills', date: '2026-12-02', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/mortgage`);

    fireEvent.click(await screen.findByRole('button', { name: /^Edit .*Bills account, \$1,500\.00$/ }));
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('Payment: Bills account');
    type(payee, '');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect((await screen.findByRole('alert')).textContent).toBe('Enter a payee.');
    const leg = (await budget.getRegister('mortgage', {})).transactions.find((t) => t.amountCents === 150000);
    expect(leg?.transferAccountId).toBe('bills');
  });

  it('is unlike a card\'s, whose add row still refuses a row with no category', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/card`);
    await startAdding('Corner Cafe');
    type(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), '12');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect((await screen.findByRole('alert')).textContent).toBe('Choose a category. Use Unallocated for income. For a transfer, choose the account in Payee.');
  });
});
