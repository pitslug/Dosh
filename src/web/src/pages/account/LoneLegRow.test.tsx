import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { FixtureOptions } from '../../api/fixtures';

// A transfer arriving as one leg only (owner, 5 December 2026; SPEC 2.4, 4.4): the register flags it, says its other side is
// missing, and offers choosing a category, which is simply its category; the invented server accepts the answer, as the real one
// does, and the flag goes. A reconciled one takes a category and stays reconciled. The whole app against the invented server,
// fresh for each test. Writes are recorded.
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
const WRITES = new Set(['createTransaction', 'updateTransaction', 'bulkTransactions']);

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

let unrecorded: Api;
function serve(loneLegs: NonNullable<FixtureOptions['loneLegs']>) {
  unrecorded = createFixtureApi({ signedIn: true, loneLegs });
  server.api = recording(unrecorded);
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
const budget = () => unrecorded.forBudget(FIXTURE_BUDGET_ID);
const at = <T,>(xs: readonly T[], i: number): T => { const v = xs[i]; if (v === undefined) throw new Error(`nothing at ${i}`); return v; };
const optionsOf = (select: HTMLElement) => [...select.querySelectorAll('option')].map((o) => o.textContent);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...new Set([...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? ''))];
};
const LONE = { budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', transferAccountId: 'bills', date: '2026-12-08', amountCents: -12000 };
const loneRow = async () => (await budget().getRegister('everyday', {})).transactions.find((t) => t.date === LONE.date && t.amountCents === LONE.amountCents);

beforeEach(() => { sessionStorage.clear(); writes = []; });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('a transfer arriving as one leg only', () => {
  it('says its other side is missing and asks for a category; the quick pick answers it', async () => {
    serve([LONE]);
    open('everyday');
    expect(await screen.findByText('Transfer to Bills account (other side missing)')).toBeTruthy();
    const pick = await screen.findByRole('combobox', { name: /^Category for Transfer to Bills account/ });
    await waitFor(() => expect(optionsOf(pick)).toContain('Living: Groceries'));
    fireEvent.change(pick, { target: { value: 'groceries' } });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ categoryId: 'groceries' });
    expect(await loneRow()).toMatchObject({ transferAccountId: 'bills', categoryId: 'groceries', loneLeg: true, needsCategory: false });
    // The row now shows its category, its Payee words unchanged.
    const cell = await screen.findByText('Transfer to Bills account (other side missing)');
    await waitFor(() => expect(cell.closest('tr')?.textContent).toContain('Living: Groceries'));
    await waitFor(() => expect(screen.queryByRole('combobox', { name: /^Category for Transfer to Bills account/ })).toBeNull());
  });

  it('opens as the ordinary row it is, says so, and Save with a category answers it, the transfer left as stored', async () => {
    serve([LONE]);
    open('everyday');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Transfer to Bills account \(other side missing\)/ }));
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
    type(category, 'Living: Groceries');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ categoryId: 'groceries' });
    expect(await loneRow()).toMatchObject({ transferAccountId: 'bills', categoryId: 'groceries', loneLeg: true, needsCategory: false });
  });

  it('a payee named in the edit row makes it an ordinary row', async () => {
    serve([LONE]);
    open('everyday');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Transfer to Bills account \(other side missing\)/ }));
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe('');
    expect(screen.getByText('The other side of this transfer is missing, so it counts as an ordinary transaction. Choose a category for it, or choose Transfer: Bills account in Payee to make the transfer whole.')).toBeTruthy();
    const category = screen.getByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
    type(category, 'Living: Groceries');
    // As an ordinary row it may take a new payee: the Payee box does not insist on an account or a saved payee.
    type(payee, 'Lone Leg Newsagent');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: null, payeeName: 'Lone Leg Newsagent', categoryId: 'groceries' });
    expect(await loneRow()).toMatchObject({ transferAccountId: null, payeeName: 'Lone Leg Newsagent', categoryId: 'groceries', loneLeg: false });
  });

  it('choosing the other account again in Payee makes the transfer whole', async () => {
    serve([LONE]);
    open('everyday');
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Transfer to Bills account \(other side missing\)/ }));
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    await waitFor(() => expect(listOf(payee)).toContain('Transfer: Bills account'));
    type(payee, 'Transfer: Bills account');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ transferAccountId: 'bills' });
    expect(await loneRow()).toMatchObject({ transferAccountId: 'bills', loneLeg: false, needsCategory: false });
    expect((await budget().getRegister('bills', {})).transactions.some((t) => t.transferAccountId === 'everyday' && t.date === LONE.date && t.amountCents === 12000)).toBe(true);
  });

  it('Delete names the row alone: a lone leg has no other side to delete', async () => {
    serve([LONE]);
    open('everyday');
    const row = (await screen.findByRole('checkbox', { name: /^Select Transfer to Bills account \(other side missing\)/ })).closest('tr') as HTMLTableRowElement;
    fireEvent.contextMenu(row.cells[2] as HTMLElement);
    fireEvent.click(within(screen.getByRole('menu')).getByRole('menuitem', { name: /Delete/ }));
    expect(screen.getByRole('alertdialog').querySelector('b')?.textContent).toBe('Delete Transfer to Bills account (other side missing), $120.00?');
  });

  it('may be split from the row menu, which opens it as a split', async () => {
    serve([LONE]);
    open('everyday');
    const row = (await screen.findByRole('checkbox', { name: /^Select Transfer to Bills account \(other side missing\)/ })).closest('tr') as HTMLTableRowElement;
    fireEvent.contextMenu(row.cells[2] as HTMLElement);
    const split = within(screen.getByRole('menu')).getByRole('menuitem', { name: /Split/ });
    expect(split.getAttribute('aria-disabled')).toBeNull();
    fireEvent.click(split);
    expect(await screen.findByRole('combobox', { name: 'Category, line 2' })).toBeTruthy();
  });

  it('when reconciled, its quick pick changes the category without asking and the row stays reconciled; Edit opens the edit row', async () => {
    serve([{ ...LONE, state: 'reconciled' }]);
    open('everyday');
    const pick = await screen.findByRole('combobox', { name: /^Category for Transfer to Bills account/ });
    await waitFor(() => expect(optionsOf(pick)).toContain('Living: Groceries'));
    fireEvent.change(pick, { target: { value: 'groceries' } });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(screen.queryByRole('button', { name: 'Yes, change' })).toBeNull();
    expect(await loneRow()).toMatchObject({ state: 'reconciled', categoryId: 'groceries', transferAccountId: 'bills' });
    fireEvent.click(screen.getByRole('button', { name: /^Edit Transfer to Bills account \(other side missing\)/ }));
    expect(await screen.findByRole('combobox', { name: /^Payee, / })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Change category' })).toBeNull();
  });
});
