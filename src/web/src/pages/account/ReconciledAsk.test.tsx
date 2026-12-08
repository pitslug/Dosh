import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { Register } from '../../api/types';

// Every category change on a reconciled row asks first, and the row stays reconciled (owner, 4 December 2026): Edit offers
// Change category beside Unlock and edit; the quick category pick and the selection bar's Change category ask in the bar
// above the list, saying how many are reconciled, and send nothing until the answer is yes.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let writes: { method: string; args: unknown[] }[] = [];
/** Reads of the register pass through this: a test may mark a row as needing a category, to draw its quick pick. */
let shape: (list: Register) => Register = (l) => l;
/** While set, a register read with a date range waits for it after taking the server's answer (its rows stay borrowed). */
let rangedHold: Promise<void> | null = null;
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
            if (typeof fn !== 'function') return fn;
            if (k === 'getRegister') {
              return async (...args: unknown[]) => {
                const answer = shape(await (fn as (...a: unknown[]) => Promise<Register>).apply(t, args));
                const hold = rangedHold;
                if (hold && (args[1] as { from?: string }).from) await hold;
                return answer;
              };
            }
            if (k !== 'updateTransaction' && k !== 'bulkTransactions') return fn;
            return (...args: unknown[]) => { writes.push({ method: k, args }); return (fn as (...a: unknown[]) => unknown).apply(t, args); };
          },
        });
      };
    },
  });
}

let qc: QueryClient;
function open(account = 'everyday') {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}
/** Nothing left to land: React's pending work flushed and no read running. A write is sent as the click happens. */
const idle = async () => { await act(async () => {}); await waitFor(() => expect(qc.isFetching()).toBe(0)); };

beforeEach(() => { sessionStorage.clear(); writes = []; shape = (l) => l; rangedHold = null; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLTableRowElement;
const grocer = () => rowOf(/^Select Harvest Lane Grocer, −\$184\.20/);
const clickTwice = (el: HTMLElement) => act(() => { fireEvent.click(el); fireEvent.click(el); });
const prompt = () => document.querySelector('tr.unlock') as HTMLTableRowElement | null;
const ask = () => screen.getByRole('alertdialog');
/**
 * The November rows here are in a past month (the fixtures' month is December), so a change of their category then asks "Move the
 * allocations too?" (owner, 5 December 2026; SPEC 4.4): in the bar above the list, or beneath the edit row. No sends the change alone.
 */
const onlyTheCategory = async () => fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Move the allocations too?' })).getByRole('button', { name: 'No, only the category' }));
const onlyTheCategoryInRow = async () => fireEvent.click(within(await screen.findByRole('group', { name: 'Move the allocations too?' })).getByRole('button', { name: 'No, only the category' }));

describe('Edit on a reconciled row', () => {
  it('asks first, from the Category cell, the keyboard and the row menu, offering Change category, Unlock and edit and Keep it locked', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await waitFor(() => expect(prompt()).toBeTruthy());
    expect([...(prompt() as HTMLElement).querySelectorAll('button')].map((b) => b.textContent)).toEqual(['Change category', 'Unlock and edit', 'Keep it locked']);
    expect(prompt()?.textContent).toContain('Its category can change and it stays reconciled.');
    expect(document.activeElement?.textContent).toBe('Change category');
    expect(screen.queryByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Keep it locked' }));
    expect(prompt()).toBeNull();

    fireEvent.click((await grocer()).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'e' });
    await waitFor(() => expect(prompt()).toBeTruthy());
    expect(screen.getByRole('button', { name: 'Change category' })).toBeTruthy();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(prompt()).toBeNull();

    fireEvent.contextMenu((await grocer()).cells[3] as HTMLElement);
    fireEvent.click(within(screen.getByRole('menu')).getByRole('menuitem', { name: /^Edit/ }));
    await waitFor(() => expect(prompt()).toBeTruthy());
    expect(screen.getByRole('button', { name: 'Change category' })).toBeTruthy();
    expect(writes).toHaveLength(0);
  });

  it('opens on its category alone after Change category, saves it without an unlock, and the row stays reconciled', async () => {
    open();
    clickTwice((await grocer()).cells[3] as HTMLElement);
    fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    expect(screen.queryByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeNull();
    expect(prompt()).toBeNull();
    fireEvent.change(box, { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await onlyTheCategoryInRow();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'household', moveAllocations: false });
    await waitFor(async () => expect((await grocer()).cells[4]?.textContent).toBe('Living: Household'));
    expect((await grocer()).querySelector('.st.r')).toBeTruthy();
  });

  it('offers only Unlock and edit on a row whose category cannot change here', async () => {
    open();
    clickTwice((await rowOf(/^Select Starting balance/)).cells[4] as HTMLElement);
    await waitFor(() => expect(prompt()).toBeTruthy());
    expect([...(prompt() as HTMLElement).querySelectorAll('button')].map((b) => b.textContent)).toEqual(['Unlock and edit', 'Keep it locked']);
    expect(prompt()?.textContent).not.toContain('Its category can change');
  });

  it('a held Enter or Space reaching the prompt’s buttons presses nothing', async () => {
    open();
    fireEvent.click((await grocer()).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'Enter' });
    const change = await screen.findByRole('button', { name: 'Change category' });
    expect(fireEvent.keyDown(change, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(screen.getByRole('button', { name: 'Unlock and edit' }), { key: ' ', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(change, { key: 'Enter' })).toBe(true);
  });

  it('a second click of a double click on Change category opens nothing more and changes nothing', async () => {
    open();
    clickTwice((await grocer()).cells[3] as HTMLElement);
    const change = await screen.findByRole('button', { name: 'Change category' });
    fireEvent.click(change, { detail: 2 });
    expect(screen.queryByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeNull();
    expect(prompt()).toBeTruthy();
  });

  it('opens a reconciled split’s line on its own Category box after Change category', async () => {
    const api = server.api.forBudget(FIXTURE_BUDGET_ID);
    await api.reconcileAccount('everyday', { bankBalanceCents: (await api.listAccounts()).find((a) => a.id === 'everyday')?.clearedBalanceCents ?? 0, addBalancingTransaction: false });
    open();
    const row = await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/);
    fireEvent.click(row.cells[2] as HTMLElement);
    fireEvent.click((row.nextElementSibling?.nextElementSibling as HTMLTableRowElement).cells[4] as HTMLElement);
    fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));
    const line2 = await screen.findByRole('combobox', { name: 'Category, line 2' });
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe(line2.getAttribute('aria-label')));
  });
});

describe('the quick category pick on a reconciled row', () => {
  beforeEach(() => {
    shape = (l) => ({ ...l, transactions: l.transactions.map((t) => (t.amountCents === -18420 ? { ...t, needsCategory: true } : t)) });
  });
  const pick = async () => within(await grocer()).findByRole('combobox', { name: 'Category for Harvest Lane Grocer' });

  it('asks in the bar above the list and sends nothing until Yes', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    const q = ask();
    expect(q.textContent).toContain('Change the category of this reconciled transaction to Living: Household?');
    expect(q.textContent).toContain('It stays reconciled. Nothing else on it changes.');
    expect(writes).toHaveLength(0);
    expect(document.activeElement?.textContent).toBe('Yes, change');
    fireEvent.click(within(q).getByRole('button', { name: 'Yes, change' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'updateTransaction', args: [expect.any(String), { categoryId: 'household' }] });
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('Keep sends nothing and puts the pick back', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    fireEvent.click(within(ask()).getByRole('button', { name: 'Keep' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(((await pick()) as HTMLSelectElement).value).toBe('');
    await idle();
    expect(writes).toHaveLength(0);
  });

  it('follows Delete’s key rule: Escape keeps, a held Enter does nothing, other keys do nothing, Enter says yes once', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    (document.activeElement as HTMLElement | null)?.blur();
    expect(fireEvent.keyDown(document.body, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.keyDown(document.body, { key: 'n' });
    fireEvent.keyDown(document.body, { key: 'e' });
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    expect(writes).toHaveLength(0);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    (document.activeElement as HTMLElement | null)?.blur();
    fireEvent.keyDown(document.body, { key: 'Enter' });
    // Then the allocations question, under the same rule: Enter (not on a button) says yes to it too.
    await screen.findByRole('alertdialog', { name: 'Move the allocations too?' });
    (document.activeElement as HTMLElement | null)?.blur();
    expect(fireEvent.keyDown(document.body, { key: 'Enter', repeat: true })).toBe(false);
    expect(writes).toHaveLength(0);
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'household', moveAllocations: true });
  });

  it('ignores the second click of a double click on Yes, change', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }), { detail: 2 });
    await idle();
    expect(writes).toHaveLength(0);
    expect(ask()).toBeTruthy();
  });

  it('while it asks, Undo waits for the answer and a right-click opens no row menu', async () => {
    open();
    fireEvent.change(await within(await rowOf(/^Select EFTPOS 4471 Bayside News/)).findByRole('combobox'), { target: { value: 'household' } });
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.getAttribute('aria-disabled')).not.toBe('true'));
    fireEvent.change(await pick(), { target: { value: 'household' } });
    expect(ask()).toBeTruthy();
    expect(undo.getAttribute('aria-disabled')).toBe('true');
    expect(undo.getAttribute('title')).toContain('Answer the question above the list first');
    expect(fireEvent.contextMenu((await grocer()).cells[3] as HTMLElement)).toBe(true);
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('undo and redo of the change ask nothing', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }));
    await onlyTheCategory();
    const undo = screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo.getAttribute('aria-disabled')).not.toBe('true'));
    await act(async () => { fireEvent.click(undo); });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/^Undone/));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    const redo = screen.getByRole('button', { name: 'Redo' });
    await waitFor(() => expect(redo.getAttribute('aria-disabled')).not.toBe('true'));
    await act(async () => { fireEvent.click(redo); });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/^Redone/));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(prompt()).toBeNull();
  });

  it('a row that is not reconciled changes at once, as before', async () => {
    open();
    fireEvent.change(await within(await rowOf(/^Select EFTPOS 4471 Bayside News/)).findByRole('combobox'), { target: { value: 'household' } });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });
});

describe('the selection bar’s Change category on ticked rows', () => {
  const tick = async (name: RegExp) => fireEvent.click(await screen.findByRole('checkbox', { name }));
  const apply = async (category: string) => {
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: category } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
  };

  it('asks when any is reconciled, saying how many, and sends the ids on Yes', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await tick(/^Select Coastline Fuel/);
    await tick(/^Select Pier Fish and Chips/);
    await apply('household');
    const q = ask();
    expect(q.textContent).toContain('Change the category of 3 transactions to Living: Household?');
    expect(q.textContent).toContain('1 of these 3 is reconciled: its category changes and it stays reconciled.');
    expect(writes).toHaveLength(0);
    fireEvent.click(within(q).getByRole('button', { name: 'Yes, change' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'setCategory', categoryId: 'household' }] });
    expect((writes[0]?.args[0] as { ids: string[] }).ids).toHaveLength(3);
  });

  it('Keep sends nothing', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await tick(/^Select Coastline Fuel/);
    await apply('household');
    fireEvent.click(within(ask()).getByRole('button', { name: 'Keep' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    await idle();
    expect(writes).toHaveLength(0);
  });

  it('does not ask when the only reconciled rows are ones it leaves alone (a transfer, a starting balance)', async () => {
    open();
    await tick(/^Select Transfer to Bills account/);
    await tick(/^Select Starting balance/);
    await tick(/^Select Coastline Fuel/);
    await apply('household');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });
});

describe('the quick category pick on any reconciled row (review, 4 December 2026)', () => {
  it('asks on a reconciled transfer the change of category on ticked rows would leave alone, and sends nothing until Yes', async () => {
    server.api = recording(createFixtureApi({
      signedIn: true,
      importedTransfers: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'bills', transferAccountId: 'mortgage', date: '2026-12-01', amountCents: -40000, state: 'reconciled' }],
    }));
    open('bills');
    const box = await screen.findByRole('combobox', { name: /^Category for Payment to / });
    const row = box.closest('tr') as HTMLTableRowElement;
    expect(row.querySelector('.st.r')).toBeTruthy();
    // A loan payment offers its one answer, the loan's payment category (review A2), and still asks first on a reconciled row.
    await waitFor(() => expect(within(box).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose a category', 'Use Home loan repayment']));
    fireEvent.change(box, { target: { value: 'homeloan' } });
    expect(ask().textContent).toContain('Change the category of this reconciled transaction to Home loan repayment?');
    await idle();
    expect(writes).toHaveLength(0);
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'updateTransaction', args: [expect.any(String), { categoryId: 'homeloan' }] });
  });
});

describe('a question in the bar above the list (review, 4 December 2026)', () => {
  const pickRec = async () => {
    shape = (l) => ({ ...l, transactions: l.transactions.map((t) => (t.amountCents === -18420 ? { ...t, needsCategory: true } : t)) });
    open();
    const pick = await within(await grocer()).findByRole('combobox', { name: 'Category for Harvest Lane Grocer' });
    await waitFor(() => expect(within(pick).getAllByRole('option').length).toBeGreaterThan(2));
    return pick;
  };

  it('closes, sending nothing, when a row it names leaves the list; Delete’s question too', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    expect(ask()).toBeTruthy();
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search' }), { target: { value: 'coastline' } });
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    await idle();
    expect(writes).toHaveLength(0);

    fireEvent.change(screen.getByRole('searchbox', { name: 'Search' }), { target: { value: '' } });
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    expect(ask().textContent).toContain('Delete these 2 transactions?');
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search' }), { target: { value: 'coastline' } });
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
  });

  it('opens no edit or add row while it asks, from a click, the Add button or the keyboard; Delete’s question too', async () => {
    const pick = await pickRec();
    fireEvent.change(pick, { target: { value: 'household' } });
    expect(ask()).toBeTruthy();
    clickTwice((await rowOf(/^Select Coastline Fuel/)).cells[3] as HTMLElement);
    fireEvent.click(screen.getByRole('button', { name: 'Add transaction' }));
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    expect(prompt()).toBeNull();
    fireEvent.click(within(ask()).getByRole('button', { name: 'Keep' }));

    fireEvent.click((await rowOf(/^Select Pier Fish and Chips/)).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'Delete' });
    expect(ask().textContent).toContain('Delete Pier Fish and Chips');
    clickTwice((await rowOf(/^Select Coastline Fuel/)).cells[3] as HTMLElement);
    fireEvent.click(screen.getByRole('button', { name: 'Add transaction' }));
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
  });

  it('is not answered by a key a control already handled (its default prevented)', async () => {
    const pick = await pickRec();
    fireEvent.change(pick, { target: { value: 'household' } });
    const handled = () => { const ev = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }); ev.preventDefault(); document.body.dispatchEvent(ev); };
    handled();
    await idle();
    expect(writes).toHaveLength(0);
    expect(ask()).toBeTruthy();
    fireEvent.click(within(ask()).getByRole('button', { name: 'Keep' }));
    fireEvent.click((await rowOf(/^Select Pier Fish and Chips/)).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'Delete' });
    handled();
    await idle();
    expect(writes).toHaveLength(0);
    expect(ask().textContent).toContain('Delete Pier Fish and Chips');
  });

  it('opens no edit row or duplicate from a row menu left open under it, nor from a row’s Edit control', async () => {
    const pick = await pickRec();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[3] as HTMLElement);
    const menu = screen.getByRole('menu');
    fireEvent.change(pick, { target: { value: 'household' } });
    expect(ask()).toBeTruthy();
    fireEvent.click(within(menu).getByRole('menuitem', { name: /Duplicate/ }));
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[3] as HTMLElement);
    expect(screen.queryByRole('menu')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: /^Edit Coastline Fuel/ }));
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    expect(ask()).toBeTruthy();
  });

  it('opens no edit row from a row menu left open under Delete’s question', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[3] as HTMLElement);
    const menu = screen.getByRole('menu');
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    expect(ask().textContent).toContain('Delete Pier Fish and Chips');
    if (menu.isConnected) fireEvent.click(within(menu).getByRole('menuitem', { name: /^Edit/ }));
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
  });

  it('asks no second question while one is asked: the quick pick under Delete’s question sends nothing', async () => {
    const pick = await pickRec();
    fireEvent.click((await rowOf(/^Select Pier Fish and Chips/)).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'Delete' });
    fireEvent.change(pick, { target: { value: 'household' } });
    await idle();
    expect(ask().textContent).toContain('Delete Pier Fish and Chips');
    expect(writes).toHaveLength(0);
    // Nor does a row not reconciled change under it.
    fireEvent.change(await within(await rowOf(/^Select EFTPOS 4471 Bayside News/)).findByRole('combobox'), { target: { value: 'household' } });
    await idle();
    expect(writes).toHaveLength(0);
  });

  it('closes while the rows are borrowed from the last read (a new range loading)', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    expect(ask()).toBeTruthy();
    let release = () => {};
    rangedHold = new Promise<void>((r) => { release = r; });
    try {
      fireEvent.click(screen.getByRole('button', { name: /^Filter/ }));
      fireEvent.click(within(await screen.findByRole('dialog', { name: 'Filter transactions' })).getByRole('button', { name: 'This year' }));
      await waitFor(() => expect(document.querySelector('.reg table')?.classList.contains('inert')).toBe(true));
      await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
      expect(writes).toHaveLength(0);
    } finally { release(); }
  });

  it('after the quick pick’s question closes the focus is on that row’s tick box', async () => {
    const pick = await pickRec();
    fireEvent.click((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    fireEvent.change(pick, { target: { value: 'household' } });
    fireEvent.click(within(ask()).getByRole('button', { name: 'Keep' }));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Select Harvest Lane Grocer, −\$184\.20/));
  });

  it('Keep leaves the selection bar’s chosen category as it was', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    fireEvent.click(within(ask()).getByRole('button', { name: 'Keep' }));
    await idle();
    expect((screen.getByRole('combobox', { name: 'New category for the selected transactions' }) as HTMLSelectElement).value).toBe('household');
    // Yes then leaves the bar's category step, as an Apply that did not ask does.
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    await waitFor(() => expect(screen.queryByRole('combobox', { name: 'New category for the selected transactions' })).toBeNull());
  });
});

// "Move the allocations too?" (owner, 5 December 2026; SPEC 4.4): after the reconciled question, from the server's preview.
describe('the allocations question in the bar above the list', () => {
  const tick = async (name: RegExp) => fireEvent.click(await screen.findByRole('checkbox', { name }));
  const apply = async (category: string) => {
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: category } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
  };
  const moves = () => screen.findByRole('alertdialog', { name: 'Move the allocations too?' });

  it('names each past month’s moves in the server’s figures and sends them with Yes', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await tick(/^Select Coastline Fuel/);
    await apply('household');
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }));
    const q = await moves();
    expect(q.textContent).toContain('November 2026: $184.20 from Groceries, $184.20 to Household.');
    expect(document.activeElement?.textContent).toBe('Yes, move them');
    expect(writes).toHaveLength(0);
    fireEvent.click(within(q).getByRole('button', { name: 'Yes, move them' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ action: 'setCategory', categoryId: 'household', moveAllocations: true });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/Allocations moved with them\.$/));
  });

  it('Cancel and Escape send nothing; a double click on Yes answers nothing; Undo waits for the answer', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await apply('household');
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }));
    fireEvent.click(within(await moves()).getByRole('button', { name: 'Cancel' }));
    await idle();
    expect(writes).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    fireEvent.click(within(ask()).getByRole('button', { name: 'Yes, change' }));
    const q = await moves();
    expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('title')).toContain('Answer the question above the list first');
    fireEvent.click(within(q).getByRole('button', { name: 'Yes, move them' }), { detail: 2 });
    expect(fireEvent.keyDown(within(q).getByRole('button', { name: 'Yes, move them' }), { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    await idle();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(writes).toHaveLength(0);
  });

  it('asks nothing when the change reaches no past month', async () => {
    open();
    await tick(/^Select Coastline Fuel/);
    await apply('household');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).not.toHaveProperty('moveAllocations');
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });
});

// The months the server leaves out, and what a tick leaves where it was (owner, 5 December 2026; SPEC 4.4).
describe('what the toast says about past months\u2019 allocations', () => {
  const toast = () => document.getElementById('toast')?.textContent ?? '';

  it('ends with the server\u2019s words for a month left out, though nothing else moved and nothing was asked', async () => {
    open('card');
    // A November swimming lesson: reconciled, and a past month.
    const november = (await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ })).find((b) => b.closest('tr')?.querySelector('.st.r'));
    fireEvent.click(november as HTMLElement);
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'fuel' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() => expect(writes.length + screen.queryAllByRole('alertdialog').length).toBeGreaterThan(0));
    const reconciledAsk = screen.queryByRole('alertdialog');
    if (reconciledAsk) fireEvent.click(within(reconciledAsk).getByRole('button', { name: 'Yes, change' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ moveAllocations: false });
    expect(screen.queryByRole('alertdialog', { name: 'Move the allocations too?' })).toBeNull();
    await waitFor(() => expect(toast()).toBe('1 given the category. November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.'));
  });

  it('says a tick that gave a past loan payment its payment category left its allocations where they were', async () => {
    server.api = recording(createFixtureApi({ signedIn: true, importedTransfers: [
      { budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', transferAccountId: 'mortgage', date: '2026-11-12', amountCents: -50000, categoryId: 'groceries' },
    ] }));
    open();
    const row = await rowOf(/^Select Payment to Home loan, −\$500\.00/);
    fireEvent.click(row.cells[2] as HTMLElement);
    fireEvent.keyDown(document.body, { key: 'c' });
    await waitFor(() => expect(toast()).toBe('Marked cleared. Its allocations stayed where they were.'));
  });
});

// Unallocated in the selection bar (owner, 4 December 2026; SPEC 4.4): offered as the row's own Category box offers it, sent
// as `isIncome: true`, and asked about under the same rule when a ticked row it reaches is reconciled.
describe('the selection bar’s Change category to Unallocated', () => {
  const tick = async (name: RegExp) => fireEvent.click(await screen.findByRole('checkbox', { name }));
  const toUnallocated = async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    const pick = await screen.findByRole('combobox', { name: 'New category for the selected transactions' });
    await within(pick).findByRole('option', { name: 'Unallocated' });
    fireEvent.change(pick, { target: { value: '__unallocated__' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
  };

  it('sends isIncome and no category for the ticked rows', async () => {
    open();
    await tick(/^Select Coastline Fuel/);
    await tick(/^Select Pier Fish and Chips/);
    await toUnallocated();
    await waitFor(() => expect(writes).toHaveLength(1));
    const body = writes[0]?.args[0] as { ids: string[]; action: string; isIncome?: boolean; categoryId?: string };
    expect({ method: writes[0]?.method, action: body.action, isIncome: body.isIncome, has: 'categoryId' in body, count: body.ids.length })
      .toEqual({ method: 'bulkTransactions', action: 'setCategory', isIncome: true, has: false, count: 2 });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('2 marked as income'));
  });

  it('asks first when a ticked row is reconciled, naming Unallocated and that only cash rows take income', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await tick(/^Select Coastline Fuel/);
    await toUnallocated();
    const q = ask();
    expect(q.textContent).toContain('Change the category of 2 transactions to Unallocated?');
    expect(q.textContent).toContain('Only rows on a cash account take income; the rest are left as they are.');
    expect(writes).toHaveLength(0);
    fireEvent.click(within(q).getByRole('button', { name: 'Yes, change' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ action: 'setCategory', isIncome: true });
  });
});

// A change to Unallocated counts only the reconciled rows it reaches (review, 4 December 2026): a row off a cash account takes
// no income, so a reconciled card row is never counted, and alone it asks nothing.
describe('the selection bar’s Change category to Unallocated counts what it reaches', () => {
  const toUnallocated = async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    const pick = await screen.findByRole('combobox', { name: 'New category for the selected transactions' });
    await within(pick).findByRole('option', { name: 'Unallocated' });
    fireEvent.change(pick, { target: { value: '__unallocated__' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
  };

  it('asks nothing when the only reconciled rows ticked are on a card, and sends at once', async () => {
    open('card');
    for (const box of await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ })) fireEvent.click(box);
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Saltbush Kitchen/ }));
    await toUnallocated();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(writes[0]?.args[0]).toMatchObject({ action: 'setCategory', isIncome: true });
  });

  it('a change to a category still asks about the same reconciled card rows', async () => {
    open('card');
    for (const box of await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ })) fireEvent.click(box);
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    const pick = await screen.findByRole('combobox', { name: 'New category for the selected transactions' });
    await within(pick).findByRole('option', { name: 'Living: Household' });
    fireEvent.change(pick, { target: { value: 'household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    expect(ask().textContent).toContain('2 of these 3 are reconciled');
    expect(writes).toHaveLength(0);
  });
});
