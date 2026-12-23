import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import type { Api, BudgetApi } from '../../api/api';
import type { FixtureOptions } from '../../api/fixtures';
import { recording } from '../../testApi';

// A loan payment's row on the register (owner, 4 December 2026; review A2 and A3): the idle row's category pick offers the
// one answer the server accepts, and a reconciled loan payment's Change category gives it the loan's payment category. The
// whole app against the invented server, fresh for each test. Writes are recorded.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { FIXTURE_MONTH } = await import('../../api/fixtures/seed');
const { openApp } = await import('../../testApp');

interface Write { method: string; args: unknown[] }
let writes: Write[] = [];
const WRITES = new Set<keyof BudgetApi>(['createTransaction', 'updateTransaction', 'bulkTransactions']);

let unrecorded: Api;
function serve(transfers: NonNullable<FixtureOptions['importedTransfers']>) {
  unrecorded = createFixtureApi({ signedIn: true, importedTransfers: transfers });
  server.api = recording(unrecorded, WRITES, (w) => writes.push(w));
}
function open(account: string) {
  openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`);
}
const budget = () => unrecorded.forBudget(FIXTURE_BUDGET_ID);
const at = <T,>(xs: readonly T[], i: number): T => { const v = xs[i]; if (v === undefined) throw new Error(`nothing at ${i}`); return v; };
const optionsOf = (select: HTMLElement) => [...select.querySelectorAll('option')].map((o) => o.textContent);
const cashLeg = async (date: string) => (await budget().getRegister('bills', {})).transactions.find((t) => t.transferAccountId === 'mortgage' && t.date === date);

beforeEach(() => { sessionStorage.clear(); writes = []; });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the category pick on a loan payment waiting for one (review A2)', () => {
  it('offers the loan\'s payment category alone, says a tick approves it, and sends it', async () => {
    serve([{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -40000, otherNeedsApproval: true }]);
    open('mortgage');
    const pick = await screen.findByRole('combobox', { name: /^Category for Payment from Bills account/ });
    await waitFor(() => expect(optionsOf(pick)).toEqual(['Choose a category', 'Use Home loan repayment']));
    expect(screen.getByText('From the bank. Tick to approve.')).toBeTruthy();
    fireEvent.change(pick, { target: { value: 'homeloan' } });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ categoryId: 'homeloan' });
    expect(await cashLeg('2026-12-10')).toMatchObject({ categoryId: 'homeloan' });
  });

  it('offers the same answer on a closed loan, named hidden while its category is hidden, where a tick gives none, and the server accepts it', async () => {
    serve([{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -40000 }]);
    const owing = (await budget().listAccounts()).find((a) => a.id === 'mortgage')?.balanceCents ?? 0;
    await budget().createTransaction({ accountId: 'mortgage', date: '2026-12-11', amountCents: -owing, payeeName: 'Paid off' });
    await budget().closeAccount('mortgage');
    // Its money moved away, the closed loan's payment category is hidden (owner, 4 December 2026: "Use {name} (hidden)").
    await budget().setAllocation(FIXTURE_MONTH, 'homeloan', 0);
    await budget().hideCategory('2026-12', 'homeloan');
    expect((await cashLeg('2026-12-10'))).toMatchObject({ needsCategory: true, tickGivesCategory: false, transferCategory: { paymentCategoryHidden: true } });
    open('bills');
    const pick = await screen.findByRole('combobox', { name: /^Category for Payment to Home loan/ });
    await waitFor(() => expect(optionsOf(pick)).toEqual(['Choose a category', 'Use Home loan repayment (hidden)']));
    fireEvent.change(pick, { target: { value: 'homeloan' } });
    await waitFor(() => expect(writes).toHaveLength(1));
    await waitFor(async () => expect(await cashLeg('2026-12-10')).toMatchObject({ categoryId: 'homeloan' }));
  });
});

describe('a reconciled loan payment (review A3)', () => {
  it('opens at once while it holds another category, saying Save gives it the payment category, and Save sends it with no question', async () => {
    serve([{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-02', amountCents: 20000, isIncome: true, state: 'reconciled' }]);
    open('bills');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Payment from Home loan, \$200\.00$/ }));
    await waitFor(() => expect(screen.getByText('Was Unallocated. Save gives it Home loan repayment.')).toBeTruthy());
    expect(screen.queryByRole('combobox', { name: /^Category, / })).toBeNull();
    expect([...document.querySelectorAll('.reg tr.editing .words')].map((w) => w.textContent)).toContain('Home loan repayment');
    expect(screen.queryByRole('button', { name: 'Change category' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ categoryId: 'homeloan' });
    expect(await cashLeg('2026-12-02')).toMatchObject({ categoryId: 'homeloan', isIncome: false, state: 'reconciled' });
  });

  it('sends nothing about its category when it already holds the payment category, and the server refuses another', async () => {
    serve([{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-02', amountCents: -20000, categoryId: 'homeloan', state: 'reconciled' }]);
    open('bills');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Payment to Home loan, −\$200\.00$/ }));
    await screen.findByRole('button', { name: 'Save' });
    expect(screen.queryByText(/Save gives it/)).toBeNull();
    const leg = await cashLeg('2026-12-02');
    await expect(budget().updateTransaction(leg?.id ?? '', { categoryId: 'groceries' })).rejects.toMatchObject({ status: 400, code: 'loan_payment_category' });
  });
});
