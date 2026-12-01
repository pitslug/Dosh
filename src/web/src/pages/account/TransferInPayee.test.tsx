import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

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
const listOf = (input: HTMLElement) => [...(document.getElementById(input.getAttribute('list') ?? '')?.querySelectorAll('option') ?? [])].map((o) => o.value);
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
  await waitFor(() => expect(listOf(payee).some((o) => !o.startsWith('Transfer: '))).toBe(true));
  const category = categoryBox();
  if (!category) throw new Error('no Category box');
  await waitFor(() => expect(listOf(category)).toContain('Groceries'));
  return {
    payee, category,
    out: screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), inn: screen.getByRole('textbox', { name: /^Amount in, new transaction/ }),
  };
}

describe('the Payee box offers transfers', () => {
  it('lists a transfer to each other open account first, then saved payees; the Category box lists none', async () => {
    const { payee, category } = await startAdding();
    const offered = listOf(payee);
    const transfers = offered.filter((o) => o.startsWith('Transfer: '));
    expect(transfers).toEqual(expect.arrayContaining(['Transfer: Bills account', 'Transfer: Offset', 'Transfer: Credit card', 'Transfer: Home loan']));
    expect(transfers).not.toContain('Transfer: Everyday');
    expect(offered.slice(0, transfers.length)).toEqual(transfers);
    expect(offered).toContain('Corner Fruit Shop');
    expect(listOf(category).some((o) => o.startsWith('Transfer'))).toBe(false);
    expect(listOf(category)).toEqual(expect.arrayContaining(['Unallocated', 'Groceries', 'Split']));
    expect(payee.getAttribute('placeholder')).toBe('Payee or transfer');
    expect(category.getAttribute('placeholder')).toBe('Category');
  });
});

describe('a transfer with no budget effect', () => {
  it('shows the quiet note in place of the Category box and saves with no category', async () => {
    const { payee, category, out } = await startAdding();
    type(category, 'Groceries');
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

describe('a repayment from cash to a loan', () => {
  it('is refused without a category, and saves with one on the cash side', async () => {
    const { payee, out } = await startAdding();
    type(payee, 'Transfer: Home loan');
    const category = categoryBox();
    if (!category) throw new Error('the Category box should stay for a repayment');
    expect(listOf(category)).not.toContain('Split');
    type(out, '1500');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose a category for this repayment.');
    expect(category.getAttribute('aria-invalid')).toBe('true');
    expect(writes).toHaveLength(0);

    type(category, 'Home loan repayment');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ accountId: 'everyday', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    const cashLeg = (await budget().getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'mortgage');
    const loanLeg = (await budget().getRegister('mortgage', {})).transactions.find((t) => t.transferAccountId === 'everyday');
    expect(cashLeg).toMatchObject({ categoryId: 'homeloan', payeeName: null });
    expect(loanLeg).toMatchObject({ categoryId: null, amountCents: 150000 });
    await waitFor(() => expect(registerRows().some((r) => r.includes('Transfer to Home loan') && r.includes('Home loan repayment'))).toBe(true));
  });

  it('accepts Unallocated, as money in from a redraw', async () => {
    const { payee, inn } = await startAdding();
    type(payee, 'Transfer: Home loan');
    type(categoryBox() as HTMLElement, 'Unallocated');
    type(inn, '200');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ amountCents: 20000, transferAccountId: 'mortgage', isIncome: true });
    expect(at(writes, 0).args[0]).not.toHaveProperty('categoryId');
  });

  it('refuses Split, and opens no lines', async () => {
    const { payee, out } = await startAdding();
    type(payee, 'Transfer: Home loan');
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
    await waitFor(() => expect((category as HTMLInputElement).value).toBe('Groceries'));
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

describe('a saved payee named like a transfer', () => {
  it('is listed as "(payee)", fills in its category only when chosen as the payee, and never for the transfer', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-01', amountCents: -1000, payeeName: 'Transfer: Home loan', categoryId: 'groceries' });
    const { payee } = await startAdding();
    await waitFor(() => expect(listOf(payee)).toContain('Transfer: Home loan (payee)'));
    expect(listOf(payee).filter((o) => o.toLowerCase() === 'transfer: home loan')).toHaveLength(1);

    type(payee, 'Transfer: Home loan');
    expect((categoryBox() as HTMLInputElement).value).toBe('');

    type(payee, 'Transfer: Home loan (payee)');
    await waitFor(() => expect((categoryBox() as HTMLInputElement).value).toBe('Groceries'));
    type(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), '12');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toEqual({ accountId: 'everyday', date: expect.any(String), amountCents: -1200, payeeName: 'Transfer: Home loan', categoryId: 'groceries' });
  });
});

describe('text that starts like a transfer', () => {
  it('is refused in the row when it names no account in the list, not saved as a new payee', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Transfer: Bils');
    type(category, 'Groceries');
    type(out, '10');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose the account from the list.');
    expect(payee.getAttribute('aria-invalid')).toBe('true');
    expect(writes).toHaveLength(0);
  });
});

describe('a transfer on a loan\'s own register', () => {
  it('asks for the category the server needs and puts it on the cash side', async () => {
    const { payee, inn } = await startAdding('mortgage');
    type(payee, 'Transfer: Everyday');
    type(inn, '500');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Choose a category for this repayment.');
    expect(writes).toHaveLength(0);

    type(categoryBox() as HTMLElement, 'Home loan repayment');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[0]).toMatchObject({ accountId: 'mortgage', amountCents: 50000, transferAccountId: 'everyday', categoryId: 'homeloan' });
    const cashLeg = (await budget().getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'mortgage');
    expect(cashLeg).toMatchObject({ categoryId: 'homeloan', amountCents: -50000 });
  });

  it('keeps the cash side\'s category when only the note changes, and refuses an emptied Payee box', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-02', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open('mortgage');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit .*Everyday, \$1,500\.00$/ }));
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('Transfer: Everyday');

    type(payee, '');
    save();
    expect((await screen.findByRole('alert')).textContent).toBe('Enter a payee.');
    expect(writes).toHaveLength(0);

    type(payee, 'Transfer: Everyday');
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
    await clickTwice(/^Select Transfer to Home loan, −\$1,500\.00/);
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
    await clickTwice(/^Select Transfer to Home loan, −\$1,500\.00/);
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

describe('the Category box beside a transfer', () => {
  it('says the category is kept from the other side on the loan side of a stored repayment, and asks for one on a new row', async () => {
    await budget().createTransaction({ accountId: 'everyday', date: '2026-12-02', amountCents: -150000, transferAccountId: 'mortgage', categoryId: 'homeloan' });
    open('mortgage');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit .*Everyday, \$1,500\.00$/ }));
    expect((await screen.findByRole('combobox', { name: /^Category, / })).getAttribute('placeholder')).toBe('Kept from the other side');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
    type(await screen.findByRole('combobox', { name: /^Payee, new transaction/ }), 'Transfer: Everyday');
    expect(categoryBox()?.getAttribute('placeholder')).toBe('Category');
  });

  it('drops a category filled in from a remembered payee when Payee becomes a transfer, and keeps one the person chose', async () => {
    const { payee, category } = await startAdding();
    type(payee, 'Corner');
    await waitFor(() => expect(listOf(payee)).toContain('Corner Fruit Shop'));
    type(payee, 'Corner Fruit Shop');
    await waitFor(() => expect((category as HTMLInputElement).value).toBe('Groceries'));
    type(payee, 'Transfer: Home loan');
    expect((categoryBox() as HTMLInputElement).value).toBe('');

    type(categoryBox() as HTMLElement, 'Home loan repayment');
    type(payee, 'Transfer: Super, Alex');
    expect((categoryBox() as HTMLInputElement).value).toBe('Home loan repayment');
  });
});

describe('the Payee box\'s width', () => {
  it('is wide enough at desktop width for "Transfer: Home loan", the same rule in the mock-up and the client', async () => {
    // Read from disk: the test run turns imported CSS into nothing. Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const rule = /^@media \(min-width: 1001px\) \{ \.reg tr\.editing:not\(\.split\) td:nth-child\(3\) input\[type=text\] \{ min-width: [\d.]+em; \} \}$/m;
    const client = fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8').match(rule)?.[0];
    const mockup = fs.readFileSync(`${cwd}/../../mockups/assets/dosh.css`, 'utf8').match(rule)?.[0];
    expect(client).toBeTruthy();
    expect(client).toBe(mockup);
  });
});
