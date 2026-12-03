import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import { MISSING_CATEGORY } from '../../register/entry';

// A transfer is chosen in the Payee box (owner, 1 December 2026; mockups/register.html). The whole app against the
// invented server, fresh for each test. Writes are recorded with the budget they went to.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

interface Write { method: string; args: unknown[] }
let writes: Write[] = [];
const WRITES = new Set(['createTransaction', 'updateTransaction']);

function recording(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (!WRITES.has(k) || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => { writes.push({ method: k, args }); return (fn as (...a: unknown[]) => unknown).apply(t, args); };
          },
        });
      };
    },
  });
}

function open(account: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

let unrecorded: Api;
beforeEach(() => { sessionStorage.clear(); writes = []; unrecorded = createFixtureApi({ signedIn: true }); server.api = recording(unrecorded); });
afterEach(() => { cleanup(); localStorage.clear(); });

const budget = () => unrecorded.forBudget(FIXTURE_BUDGET_ID);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
/** Every answer the box's list offers (its labels, in order), opening the list if it is closed. */
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...new Set([...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? ''))];
};
const at = <T,>(xs: readonly T[], i: number): T => { const v = xs[i]; if (v === undefined) throw new Error(`nothing at ${i}`); return v; };
const registerRows = () => [...document.querySelectorAll('table tbody tr')].map((r) => r.textContent ?? '');
const save = () => fireEvent.click(screen.getByRole('button', { name: 'Save' }));
const categoryBox = (name = /^Category, new transaction/) => screen.queryByRole('combobox', { name });
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLElement;
const clickTwice = async (name: RegExp) => { const row = await rowOf(name); fireEvent.click(row); fireEvent.click(row); };

async function startAdding(account = 'everyday') {
  open(account);
  fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
  const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
  // The accounts, categories and saved payees arrive from the server after the row opens.
  await waitFor(() => expect(listOf(payee).some((o) => !o.startsWith('Transfer: ') && !o.startsWith('Payment: '))).toBe(true));
  const category = categoryBox();
  if (!category) throw new Error('no Category box');
  await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
  return {
    payee, category,
    out: screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), inn: screen.getByRole('textbox', { name: /^Amount in, new transaction/ }),
  };
}

describe('the Payee box offers payments and transfers', () => {
  it('lists a payment to each card and loan, then a transfer to each other open account, then saved payees; the Category box lists none', async () => {
    const { payee, category } = await startAdding();
    const offered = listOf(payee);
    const payments = offered.filter((o) => o.startsWith('Payment: '));
    const transfers = offered.filter((o) => o.startsWith('Transfer: '));
    expect(payments).toEqual(['Payment: Credit card', 'Payment: Home loan']);
    expect(transfers).toEqual(expect.arrayContaining(['Transfer: Bills account', 'Transfer: Offset', 'Transfer: Super, Alex']));
    expect(transfers).not.toContain('Transfer: Everyday');
    expect(offered.slice(0, payments.length + transfers.length)).toEqual([...payments, ...transfers]);
    expect(offered).toContain('Corner Fruit Shop');
    expect(listOf(category).some((o) => o.startsWith('Transfer'))).toBe(false);
    expect(listOf(category)).toEqual(expect.arrayContaining(['Unallocated', 'Living: Groceries', 'Split']));
    expect(payee.getAttribute('placeholder')).toBe('Payee or transfer');
    expect(category.getAttribute('placeholder')).toBe('Category');
  });

  it('names the cash account as the payment on a loan\'s own register', async () => {
    const { payee } = await startAdding('mortgage');
    expect(listOf(payee).filter((o) => o.startsWith('Payment: '))).toEqual(['Payment: Everyday', 'Payment: Bills account', 'Payment: Offset']);
  });
});

describe('a card payment', () => {
  it('shows the card\'s payment category as words, sends none, and reads as a payment on both registers', async () => {
    const { payee, category, out } = await startAdding();
    type(category, 'Living: Groceries');
    type(payee, 'Payment: Credit card');
    expect(categoryBox()).toBeNull();
    expect(screen.queryByText('No category on a transfer')).toBeNull();
    expect(payee.closest('tr')?.textContent).toContain('Credit card payment');
    type(out, '420');
    save();

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toEqual({ accountId: 'everyday', date: expect.any(String), amountCents: -42000, transferAccountId: 'card' });
    await waitFor(() => expect(registerRows().some((r) => r.includes('Payment to Credit card') && r.includes('Credit card payment'))).toBe(true));
    cleanup();
    open('card');
    await waitFor(() => expect(registerRows().some((r) => r.includes('Payment from Everyday') && r.includes('Credit card payment'))).toBe(true));
  });

  it('opens a stored card payment showing its payment category, read-only, from the card\'s register', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -42000, transferAccountId: 'card' });
    open('card');
    await clickTwice(/^Select Payment from Everyday, \$420\.00/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('Payment: Everyday');
    expect(screen.queryByRole('combobox', { name: /^Category, / })).toBeNull();
    expect(payee.closest('tr')?.textContent).toContain('Credit card payment');
    type(screen.getByRole('textbox', { name: /^Note, / }), 'December');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ memo: 'December' });
  });
});

describe('a transfer with no budget effect', () => {
  it('shows the quiet note in place of the Category box and saves with no category', async () => {
    const { payee, category, out } = await startAdding();
    type(category, 'Living: Groceries');
    type(payee, 'Transfer: Bills account');
    expect(categoryBox()).toBeNull();
    expect(screen.getByText('No category on a transfer')).toBeTruthy();
    type(out, '50');
    save();

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toEqual({ accountId: 'everyday', date: expect.any(String), amountCents: -5000, transferAccountId: 'bills' });
    await waitFor(() => expect(registerRows().some((r) => r.includes('Transfer to Bills account'))).toBe(true));
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('a loan payment from cash', () => {
  it('fills in the loan\'s payment category and saves it on the cash side; the loan side shows it too', async () => {
    const { payee, out } = await startAdding();
    type(payee, 'Payment: Home loan');
    const category = categoryBox();
    if (!category) throw new Error('the Category box should stay for a loan payment');
    expect((category as HTMLInputElement).value).toBe('Home loan repayment');
    expect(listOf(category)).not.toContain('Split');
    type(out, '1500');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ accountId: 'everyday', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    const cashLeg = (await budget().getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'mortgage');
    const loanLeg = (await budget().getRegister('mortgage', {})).transactions.find((t) => t.transferAccountId === 'everyday');
    expect(cashLeg).toMatchObject({ categoryId: 'homeloan', payeeName: null });
    expect(loanLeg).toMatchObject({ categoryId: null, amountCents: 150000, transferCategory: { categoryId: 'homeloan', categoryName: 'Home loan repayment', isIncome: false, fixed: false } });
    await waitFor(() => expect(registerRows().some((r) => r.includes('Payment to Home loan') && r.includes('Home loan repayment'))).toBe(true));
    cleanup();
    open('mortgage');
    await waitFor(() => expect(registerRows().some((r) => r.includes('Payment from Everyday') && r.includes('Home loan repayment'))).toBe(true));
  });

  it('is refused when the filled-in category is taken away', async () => {
    const { payee, out } = await startAdding();
    type(payee, 'Payment: Home loan');
    type(categoryBox() as HTMLElement, '');
    type(out, '1500');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose a category for this repayment.');
    expect(categoryBox()?.getAttribute('aria-invalid')).toBe('true');
    expect(writes).toHaveLength(0);
  });

  it('switches the untouched fill to Unallocated for a redraw and back, and reads as a payment from the loan (owner, 3 December 2026)', async () => {
    const { payee, out, inn } = await startAdding();
    type(payee, 'Payment: Home loan');
    const value = () => (categoryBox() as HTMLInputElement).value;
    type(inn, '200');
    expect(value()).toBe('Unallocated');
    type(inn, '');
    expect(value()).toBe('Home loan repayment');
    type(out, '50');
    expect(value()).toBe('Home loan repayment');
    type(out, '');
    type(inn, '200');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ amountCents: 20000, transferAccountId: 'mortgage', isIncome: true });
    expect(at(writes, 0).args[0]).not.toHaveProperty('categoryId');
    await waitFor(() => expect(registerRows().some((r) => r.includes('Payment from Home loan') && r.includes('Unallocated'))).toBe(true));
  });

  it('never changes a category the person chose', async () => {
    const { payee, inn } = await startAdding();
    type(payee, 'Payment: Home loan');
    type(categoryBox() as HTMLElement, 'Living: Groceries');
    type(inn, '200');
    expect((categoryBox() as HTMLInputElement).value).toBe('Living: Groceries');
    type(payee, 'Transfer: Super, Alex');
    expect((categoryBox() as HTMLInputElement).value).toBe('Living: Groceries');
  });

  it('accepts Unallocated, as money in from a redraw', async () => {
    const { payee, inn } = await startAdding();
    type(payee, 'Payment: Home loan');
    type(categoryBox() as HTMLElement, 'Unallocated');
    type(inn, '200');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ amountCents: 20000, transferAccountId: 'mortgage', isIncome: true });
    expect(at(writes, 0).args[0]).not.toHaveProperty('categoryId');
  });

  it('refuses Split, and opens no lines', async () => {
    const { payee, out } = await startAdding();
    type(payee, 'Payment: Home loan');
    type(categoryBox() as HTMLElement, 'Split');
    expect(screen.queryAllByRole('combobox', { name: /^Category, line \d+$/ })).toHaveLength(0);
    type(out, '30');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('A transfer cannot be split.');
    expect(writes).toHaveLength(0);
  });
});

describe('editing a transfer', () => {
  it('shows it in Payee with the focus there, and becomes an ordinary row when Payee changes to a payee', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -6000, transferAccountId: 'bills' });
    open('everyday');
    await clickTwice(/^Select Transfer to Bills account, −\$60\.00/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('Transfer: Bills account');
    await waitFor(() => expect(document.activeElement).toBe(payee));
    expect(screen.getByText('No category on a transfer')).toBeTruthy();

    // A saved payee, once the search has offered it, fills in the category it last had.
    type(payee, 'Corner');
    await waitFor(() => expect(listOf(payee)).toContain('Corner Fruit Shop'));
    type(payee, 'Corner Fruit Shop');
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect((category as HTMLInputElement).value).toBe('Living: Groceries'));
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: null, payeeName: 'Corner Fruit Shop', categoryId: 'groceries' });
  });

  it('turns an ordinary row into a transfer when Payee changes to one, sending no payee', async () => {
    open('everyday');
    await clickTwice(/^Select Corner Fruit Shop, −\$34\.60/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, Corner Fruit Shop/ });
    type(payee, 'Transfer: Offset');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: 'offset', categoryId: null });
    await waitFor(() => expect(registerRows().some((r) => r.includes('Transfer to Offset'))).toBe(true));
  });
});

describe('a saved payee named like a payment', () => {
  it('is listed as "(payee)", fills in its own category only when chosen as the payee, and the loan\'s for the payment', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-01', amountCents: -1000, payeeName: 'Payment: Home loan', categoryId: 'groceries' });
    const { payee } = await startAdding();
    await waitFor(() => expect(listOf(payee)).toContain('Payment: Home loan (payee)'));
    expect(listOf(payee).filter((o) => o.toLowerCase() === 'payment: home loan')).toHaveLength(1);

    type(payee, 'Payment: Home loan');
    expect((categoryBox() as HTMLInputElement).value).toBe('Home loan repayment');

    type(payee, 'Payment: Home loan (payee)');
    await waitFor(() => expect((categoryBox() as HTMLInputElement).value).toBe('Living: Groceries'));
    type(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), '12');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toEqual({ accountId: 'everyday', date: expect.any(String), amountCents: -1200, payeeName: 'Payment: Home loan', categoryId: 'groceries' });
  });
});

describe('text that starts like a transfer', () => {
  it('is refused in the row when it names no account in the list, not saved as a new payee', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Transfer: Bils');
    type(category, 'Living: Groceries');
    type(out, '10');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose the account from the list.');
    expect(payee.getAttribute('aria-invalid')).toBe('true');
    expect(writes).toHaveLength(0);
  });

  it('refuses "Payment: Ho" the same way', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Payment: Ho');
    type(category, 'Living: Groceries');
    type(out, '10');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose the account from the list.');
    expect(payee.getAttribute('aria-invalid')).toBe('true');
    expect(writes).toHaveLength(0);
  });
});

describe('a payment on a loan\'s own register', () => {
  it('fills in the loan\'s category, Unallocated for a redraw, and puts it on the cash side', async () => {
    const { payee, out, inn } = await startAdding('mortgage');
    type(payee, 'Payment: Everyday');
    expect((categoryBox() as HTMLInputElement).value).toBe('Home loan repayment');
    type(out, '500');
    expect((categoryBox() as HTMLInputElement).value).toBe('Unallocated');
    type(out, '');
    type(inn, '500');
    expect((categoryBox() as HTMLInputElement).value).toBe('Home loan repayment');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ accountId: 'mortgage', amountCents: 50000, transferAccountId: 'everyday', categoryId: 'homeloan' });
    const cashLeg = (await budget().getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'mortgage');
    expect(cashLeg).toMatchObject({ categoryId: 'homeloan', amountCents: -50000 });
  });

  it('keeps the cash side\'s category when only the note changes, and refuses an emptied Payee box', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-02', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open('mortgage');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Payment from Everyday, \$1,500\.00$/ }));
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('Payment: Everyday');
    expect((screen.getByRole('combobox', { name: /^Category, / }) as HTMLInputElement).value).toBe('Home loan repayment');

    type(payee, '');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Enter a payee.');
    expect(writes).toHaveLength(0);

    type(payee, 'Payment: Everyday');
    type(screen.getByRole('textbox', { name: /^Note, / }), 'extra');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ memo: 'extra' });
    const cashLeg = (await budget().getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'mortgage');
    expect(cashLeg).toMatchObject({ categoryId: 'homeloan' });
  });
});

describe('a stored transfer\'s Payee box', () => {
  it('refuses text that would make a new payee, so a stray keystroke never unlinks the transfer; an existing payee still does', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open('everyday');
    await clickTwice(/^Select Payment to Home loan, −\$1,500\.00/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    type(payee, '5Transfer: Home loan');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose a payee or an account from the list.');
    expect(payee.getAttribute('aria-invalid')).toBe('true');
    expect(writes).toHaveLength(0);

    type(payee, 'Corner');
    await waitFor(() => expect(listOf(payee)).toContain('Corner Fruit Shop'));
    type(payee, 'Corner Fruit Shop');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: null, payeeName: 'Corner Fruit Shop' });
  });

  it('clears the stored category when a repayment becomes a transfer with no budget effect', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open('everyday');
    await clickTwice(/^Select Payment to Home loan, −\$1,500\.00/);
    type(await screen.findByRole('combobox', { name: /^Payee, / }), 'Transfer: Bills account');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: 'bills', categoryId: null, isIncome: false });
  });

  it('moves a transfer from one account to another', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -6000, transferAccountId: 'bills' });
    open('everyday');
    await clickTwice(/^Select Transfer to Bills account, −\$60\.00/);
    type(await screen.findByRole('combobox', { name: /^Payee, / }), 'Transfer: Offset');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: 'offset', categoryId: null, isIncome: false });
  });

  it('keeps its own closed account in the list, so the row opens as it is and saves a note alone', async () => {
    const b = budget();
    await b.reopenAccount('oldsave');
    await b.createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -4000, transferAccountId: 'oldsave' });
    await b.createTransaction({ accountId: 'oldsave', date: '2026-12-09', amountCents: -4000, transferAccountId: 'everyday' });
    await b.closeAccount('oldsave');
    open('everyday');
    await clickTwice(/^Select Transfer to Old savings, −\$40\.00/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('Transfer: Old savings');
    expect(listOf(payee)).toContain('Transfer: Old savings');
    type(screen.getByRole('textbox', { name: /^Note, / }), 'tidy up');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ memo: 'tidy up' });
  });
});

describe('a starting balance', () => {
  it('is offered no transfer in its Payee box', async () => {
    const start = (await budget().getRegister('everyday', {})).transactions.find((t) => t.isStartingBalance);
    if (!start) throw new Error('no starting balance');
    await budget().updateTransaction(start.id, { unlock: true });
    open('everyday');
    await clickTwice(/^Select Starting balance/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    // The accounts are loaded before the register shows, so the list is complete once the row opens.
    expect(listOf(payee).some((o) => o.startsWith('Transfer'))).toBe(false);
  });
});

describe('the Category box beside a stored transfer', () => {
  // Transfers an import brought in with no category: the server flags them, and reports no category on either leg.
  function imported() {
    unrecorded = createFixtureApi({
      signedIn: true,
      importedTransfers: [
        { budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -40000 },
        { budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'super-a', date: '2026-12-11', amountCents: -30000 },
      ],
    });
    server.api = recording(unrecorded);
  }
  async function expectEmptyAndRequired(account: string, row: RegExp, words: string) {
    open(account);
    fireEvent.click(await screen.findByRole('button', { name: row }));
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    expect((category as HTMLInputElement).value).toBe('');
    expect(category.getAttribute('placeholder')).toBe('Category');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe(words);
    expect(writes).toHaveLength(0);
    cleanup();
  }

  it('is empty and required on both registers of an imported loan payment with no category', async () => {
    imported();
    await expectEmptyAndRequired('mortgage', /^Edit Payment from Bills account, \$400\.00$/, 'Choose a category for this repayment.');
    await expectEmptyAndRequired('bills', /^Edit Payment to Home loan, −\$400\.00$/, 'Choose a category for this repayment.');
  });

  // Tracking accounts have no register in the web client, so the tracking leg is checked only in entry.test.ts.
  it('is empty and required on the cash register of an imported transfer to a tracking account with no category (the tracking leg has no register)', async () => {
    imported();
    await expectEmptyAndRequired('bills', /^Edit Transfer to Super, Alex, −\$300\.00$/, 'Choose a category for this transfer.');
  });

  it('shows a stored repayment\'s real category on the loan\'s register, and changes it to another or to income from there', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-02', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open('mortgage');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Payment from Everyday, \$1,500\.00$/ }));
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    expect((category as HTMLInputElement).value).toBe('Home loan repayment');
    type(category, 'Living: Groceries');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ categoryId: 'groceries' });
    const cashLeg = () => budget().getRegister('everyday', {}).then((r) => r.transactions.find((t) => t.transferAccountId === 'mortgage'));
    expect(await cashLeg()).toMatchObject({ categoryId: 'groceries', isIncome: false });

    fireEvent.click(await screen.findByRole('button', { name: /^Edit Payment from Everyday, \$1,500\.00$/ }));
    const again = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect((again as HTMLInputElement).value).toBe('Living: Groceries'));
    type(again, 'Unallocated');
    save();
    await waitFor(() => expect(writes).toHaveLength(2));
    expect(at(writes, 1).args[1]).toEqual({ isIncome: true });
    expect(await cashLeg()).toMatchObject({ categoryId: null, isIncome: true });
  });

  it('takes a category filled in from a remembered payee away when Payee becomes a transfer, puts the loan\'s in for a loan payment, and keeps one the person chose', async () => {
    const { payee, category } = await startAdding();
    type(payee, 'Corner');
    await waitFor(() => expect(listOf(payee)).toContain('Corner Fruit Shop'));
    type(payee, 'Corner Fruit Shop');
    await waitFor(() => expect((category as HTMLInputElement).value).toBe('Living: Groceries'));
    type(payee, 'Payment: Home loan');
    expect((categoryBox() as HTMLInputElement).value).toBe('Home loan repayment');
    type(payee, 'Transfer: Super, Alex');
    expect((categoryBox() as HTMLInputElement).value).toBe('');

    type(categoryBox() as HTMLElement, 'Living: Groceries');
    type(payee, 'Payment: Home loan');
    expect((categoryBox() as HTMLInputElement).value).toBe('Living: Groceries');
  });

  it('takes an untouched fill away when Payee is overtyped with a new payee, and a remembered payee still fills its own', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Payment: Home loan');
    expect((category as HTMLInputElement).value).toBe('Home loan repayment');
    type(payee, 'Hardware store');
    expect((categoryBox() as HTMLInputElement).value).toBe('');

    type(payee, 'Corner');
    await waitFor(() => expect(listOf(payee)).toContain('Corner Fruit Shop'));
    type(payee, 'Corner Fruit Shop');
    await waitFor(() => expect((categoryBox() as HTMLInputElement).value).toBe('Living: Groceries'));
    type(payee, 'Corner Fruit Shop Deli');
    expect((categoryBox() as HTMLInputElement).value).toBe('');
    type(out, '12');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe(MISSING_CATEGORY);
    expect(writes).toHaveLength(0);
  });
});

describe('a stored row on a hidden category', () => {
  /** A loan that is paid from Everyday, brought back to zero and closed, so its payment category is hidden. */
  async function closedLoan() {
    const b = budget();
    const loan = await b.createAccount({ name: 'Car loan', group: 'loan', openingCents: 0, asAt: '2026-12-01' });
    if (!loan.paymentCategoryId) throw new Error('no payment category');
    await b.createTransaction({ accountId: 'everyday', date: '2026-12-05', amountCents: -50000, transferAccountId: loan.id, categoryId: loan.paymentCategoryId });
    await b.createTransaction({ accountId: loan.id, date: '2026-12-06', amountCents: -50000, payeeName: 'Written off' });
    await b.closeAccount(loan.id);
    return loan.id;
  }
  async function noteOnly(account: string, row: RegExp, shows: string) {
    open(account);
    fireEvent.click(await screen.findByRole('button', { name: row }));
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    expect((category as HTMLInputElement).value).toBe(shows);
    expect(listOf(category)).toContain(shows);
    type(screen.getByRole('textbox', { name: /^Note, / }), 'tidy up');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ memo: 'tidy up' });
    writes = [];
    cleanup();
  }

  it('opens a plain row showing its hidden category, and saves a note alone', async () => {
    await budget().updateCategory('groceries', { isHidden: true });
    await noteOnly('everyday', /^Edit Corner Fruit Shop, −\$34\.60$/, 'Living: Groceries (hidden)');
  });

  it('opens a payment to a closed loan showing its hidden payment category, from the cash register and from the loan\'s', async () => {
    const loan = await closedLoan();
    await noteOnly('everyday', /^Edit Payment to Car loan, −\$500\.00$/, 'Car loan (hidden)');
    await noteOnly(loan, /^Edit Payment from Everyday, \$500\.00$/, 'Car loan (hidden)');
  });

  it('is not offered on a new row', async () => {
    await budget().updateCategory('groceries', { isHidden: true });
    open('everyday');
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    const box = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    await waitFor(() => expect(listOf(box)).toContain('Home loan repayment'));
    expect(listOf(box).filter((o) => o.toLowerCase().startsWith('groceries'))).toEqual([]);
  });

  it('clears an untouched Unallocated fill when the money goes out and the loan\'s payment category is hidden', async () => {
    await closedLoan();
    open('everyday');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Payment to Car loan, −\$500\.00$/ }));
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    const category = () => screen.getByRole('combobox', { name: /^Category, / }) as HTMLInputElement;
    const out = screen.getByRole('textbox', { name: /^Amount out, / }), inn = screen.getByRole('textbox', { name: /^Amount in, / });
    type(category(), '');
    type(out, '');
    type(inn, '200');
    type(payee, 'Payment: Car');
    type(payee, 'Payment: Car loan');
    expect(category().value).toBe('Unallocated');
    type(inn, '');
    expect(category().value).toBe('');
    type(out, '200');
    expect(category().value).toBe('');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose a category for this repayment.');
    expect(writes).toHaveLength(0);
  });
});
