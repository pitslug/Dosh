import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

// A reconciled row's category may change without an unlock (owner, 2 December 2026; SPEC 4.4, ReconciledLock): in the
// account register Edit on a reconciled row asks first (owner, 4 December 2026), and Change category opens the edit row with
// only Category to type in; Unlock and edit is the way to anything else.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { ApiError } = await import('../../api');

let updates: unknown[][] = [];
let previews: unknown[][] = [];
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
            if (typeof fn !== 'function' || (k !== 'updateTransaction' && k !== 'previewTransactionMoves')) return fn;
            return (...args: unknown[]) => { (k === 'updateTransaction' ? updates : previews).push(args); return (fn as (...a: unknown[]) => unknown).apply(t, args); };
          },
        });
      };
    },
  });
}

function open(account = 'everyday') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); updates = []; previews = []; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const grocer = async () => (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ })).closest('tr') as HTMLTableRowElement;
/** A double click: both clicks inside one `act`, so the second reads the first's current row before React draws again. */
const clickTwice = (el: HTMLElement) => act(() => { fireEvent.click(el); fireEvent.click(el); });
/** "Move the allocations too?" beneath the edit row (SPEC 4.4). */
const moves = () => screen.findByRole('group', { name: 'Move the allocations too?' });
/** Change category in the prompt Edit opens on a reconciled row. */
const changeCategory = async () => fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));

describe('a reconciled row in the account register', () => {
  it('opens on its Category alone from the Category cell after Change category, and saves the category without an unlock', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeNull();
    expect(screen.queryByRole('textbox', { name: /^Note, Harvest Lane Grocer/ })).toBeNull();
    expect(screen.getByText(/only the category can change/)).toBeTruthy();
    fireEvent.change(box, { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    // A November row (the fixtures' month is December): Save asks about its allocations first (SPEC 4.4); No sends the change alone.
    fireEvent.click(within(await moves()).getByRole('button', { name: 'No, only the category' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'household', moveAllocations: false });
    await waitFor(async () => expect((await grocer()).cells[4]?.textContent).toBe('Living: Household'));
    expect((await grocer()).querySelector('.st.r')).toBeTruthy();
  });

  it('asks beneath the row whether to move a past month’s allocations, in the server’s figures, and sends them with Yes', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const question = await moves();
    expect(question.textContent).toContain('November 2026: $184.20 from Groceries, $184.20 to Household.');
    expect(document.activeElement?.textContent).toBe('Yes, move them');
    expect(updates).toHaveLength(0);
    fireEvent.click(within(question).getByRole('button', { name: 'Yes, move them' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'household', moveAllocations: true });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Category changed. The row stays reconciled. Its allocations moved with it.'));
  });

  it('takes the question away when the row is changed, and asks again on Save; a double click answers nothing, and Cancel sends nothing', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    fireEvent.change(box, { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await moves();
    fireEvent.change(box, { target: { value: 'Living: Fuel' } });
    await waitFor(() => expect(screen.queryByRole('group', { name: 'Move the allocations too?' })).toBeNull());
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const question = await moves();
    expect(question.textContent).toContain('$184.20 to Fuel.');
    fireEvent.click(within(question).getByRole('button', { name: 'Yes, move them' }), { detail: 2 });
    // A key still held from Save never presses Yes or No.
    expect(fireEvent.keyDown(within(question).getByRole('button', { name: 'Yes, move them' }), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(within(question).getByRole('button', { name: 'No, only the category' }), { key: ' ', repeat: true })).toBe(false);
    expect(updates).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.querySelectorAll('tr.editing')).toHaveLength(0));
    expect(updates).toHaveLength(0);
  });

  it('asks the server on every Save of an edit, a category named or not, and sends at once when nothing moves', async () => {
    open();
    const row = (await screen.findByRole('checkbox', { name: /^Select Saltbush Kitchen/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(row.cells[5] as HTMLElement);
    fireEvent.change(await screen.findByRole('textbox', { name: /^Note, Saltbush Kitchen/ }), { target: { value: 'Birthday' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(previews).toHaveLength(1);
    expect(previews[0]?.[1]).toEqual({ memo: 'Birthday' });
    expect(updates[0]?.[1]).toEqual({ memo: 'Birthday' });
    expect(screen.queryByRole('group', { name: 'Move the allocations too?' })).toBeNull();
  });

  it('saves at once when the preview only leaves a month out, and ends the toast with the server’s words for it', async () => {
    open('card');
    const november = (await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ })).find((b) => b.closest('tr')?.querySelector('.st.r'));
    clickTwice((november?.closest('tr') as HTMLTableRowElement).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Bayside Aquatic Centre/ }), { target: { value: 'Living: Fuel' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'fuel', moveAllocations: false });
    expect(screen.queryByRole('group', { name: 'Move the allocations too?' })).toBeNull();
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(
      'Category changed. The row stays reconciled. November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.'));
  });

  it('words the toast from what the write’s answer says it applied, never from the preview or the Yes', async () => {
    // The preview offered November's move; between it and Yes the write's own plan left November out (another tab changed an
    // allocation): its answer names no month moved, so the toast says nothing moved and gives the server's words for November.
    const real = server.api;
    const leftOut = { month: '2026-11', words: 'November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.' };
    server.api = new Proxy(real, { get: (t, k: string) => (k !== 'forBudget' ? (t as unknown as Record<string, unknown>)[k]
      : (id: string) => new Proxy(real.forBudget(id), { get: (b, m: string) => (m === 'updateTransaction'
        ? async (...args: Parameters<BudgetApi['updateTransaction']>) => ({ ...(await b.updateTransaction(...args)), allocationMoves: { months: [], leftOut: [leftOut] } })
        : (b as unknown as Record<string, unknown>)[m]) })) }) as typeof real;
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.click(within(await moves()).getByRole('button', { name: 'Yes, move them' }));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(`Category changed. The row stays reconciled. ${leftOut.words}`));
    expect(document.getElementById('toast')?.textContent).not.toContain('moved');
  });

  it('opens on its Category from the keyboard too', async () => {
    open();
    fireEvent.click((await grocer()).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'e' });
    await changeCategory();
    expect(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('asks to unlock it from any other cell too', async () => {
    open();
    clickTwice((await grocer()).cells[3] as HTMLElement);
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeNull();
  });

  it('still asks to unlock a reconciled transfer with no category, and a starting balance', async () => {
    open();
    const transfer = (await screen.findByRole('checkbox', { name: /^Select Transfer to Bills account/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(transfer.cells[4] as HTMLElement);
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: /^Category, / })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Keep it locked' }));
    const start = (await screen.findByRole('checkbox', { name: /^Select Starting balance/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(start.cells[4] as HTMLElement);
    expect(await screen.findByRole('button', { name: 'Unlock and edit' })).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: /^Category, / })).toBeNull();
  });

  it('saves a reconciled split’s line categories, its amounts and notes as they were', async () => {
    const api = server.api.forBudget(FIXTURE_BUDGET_ID);
    const split = (await api.getRegister('everyday', {})).transactions.find((t) => t.splits.length === 2);
    await api.reconcileAccount('everyday', { bankBalanceCents: (await api.listAccounts()).find((a) => a.id === 'everyday')?.clearedBalanceCents ?? 0, addBalancingTransaction: false });
    updates = [];
    open();
    const row = (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$257\.40/ })).closest('tr') as HTMLTableRowElement;
    expect(row.querySelector('.st.r')).toBeTruthy();
    clickTwice(row.cells[4] as HTMLElement);
    await changeCategory();
    const line2 = await screen.findByRole('combobox', { name: 'Category, line 2' });
    expect(screen.queryByRole('textbox', { name: /^Amount out, line/ })).toBeNull();
    fireEvent.change(line2, { target: { value: 'Living: Fuel' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[0]).toBe(split?.id);
    expect(updates[0]?.[1]).toEqual({ splits: [
      { categoryId: 'groceries', amountCents: -21840 }, { categoryId: 'fuel', amountCents: -3900 },
    ] });
  });

  it('shows the server’s words in the locked row when it refuses', async () => {
    const real = server.api;
    server.api = new Proxy(real, { get: (t, k: string) => (k !== 'forBudget' ? (t as unknown as Record<string, unknown>)[k]
      : (id: string) => new Proxy(real.forBudget(id), { get: (b, m: string) => (m === 'updateTransaction'
        ? () => Promise.reject(new ApiError(409, 'This transaction is reconciled. Unlock it before changing it.'))
        : (b as unknown as Record<string, unknown>)[m]) })) }) as typeof real;
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.click(within(await moves()).getByRole('button', { name: 'No, only the category' }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('This transaction is reconciled. Unlock it before changing it.');
    expect(alert.closest('tr')?.classList.contains('problem')).toBe(true);
    expect(within(alert.closest('tbody') as HTMLElement).getByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeTruthy();
  });
});
