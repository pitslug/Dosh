import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { Register } from '../../api/types';
import { MOVE_ALLOCATIONS_TEXT } from '../../labels';

// Questions in the bar above the list (owner, 8 December 2026: a category change on a reconciled row asks nothing because it is
// reconciled): the allocations question a change of category on a past month's row asks, Delete's question, and the rules every
// question follows (Delete's keys, closing when its rows leave the list, nothing opening under it). The quick category pick on
// the November grocer row (a past month) is the usual way to raise the allocations question.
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
const ask = () => screen.getByRole('alertdialog');
/** The question in the bar, once it is asked (the allocations question waits for the server's preview). */
const asked = () => screen.findByRole('alertdialog');
/**
 * The November rows here are in a past month (the fixtures' month is December), so a change of their category then asks "Move the
 * allocations too?" (owner, 5 December 2026; SPEC 4.4): in the bar above the list, or beneath the edit row. No sends the change alone.
 */
const onlyTheCategory = async () => fireEvent.click(within(await screen.findByRole('alertdialog', { name: MOVE_ALLOCATIONS_TEXT.question })).getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.no }));

describe('the quick category pick on a reconciled row of a past month', () => {
  beforeEach(() => {
    shape = (l) => ({ ...l, transactions: l.transactions.map((t) => (t.amountCents === -18420 ? { ...t, needsCategory: true } : t)) });
  });
  const pick = async () => within(await grocer()).findByRole('combobox', { name: 'Category for Harvest Lane Grocer' });

  it('Cancel sends nothing and puts the pick back', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    fireEvent.click(within(await asked()).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(((await pick()) as HTMLSelectElement).value).toBe('');
    await idle();
    expect(writes).toHaveLength(0);
  });

  it('follows Delete’s key rule: Escape keeps, a held Enter does nothing, other keys do nothing, Enter says yes once', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    await asked();
    (document.activeElement as HTMLElement | null)?.blur();
    expect(fireEvent.keyDown(document.body, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.keyDown(document.body, { key: 'n' });
    fireEvent.keyDown(document.body, { key: 'e' });
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    expect(writes).toHaveLength(0);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    await screen.findByRole('alertdialog', { name: MOVE_ALLOCATIONS_TEXT.question });
    (document.activeElement as HTMLElement | null)?.blur();
    expect(fireEvent.keyDown(document.body, { key: 'Enter', repeat: true })).toBe(false);
    expect(writes).toHaveLength(0);
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'household', moveAllocations: true });
  });

  it('ignores the second click of a double click on Yes, move them', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
    fireEvent.click(within(await asked()).getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.yes }), { detail: 2 });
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
    await asked();
    expect(undo.getAttribute('aria-disabled')).toBe('true');
    expect(undo.getAttribute('title')).toContain('Answer the question above the list first');
    expect(fireEvent.contextMenu((await grocer()).cells[3] as HTMLElement)).toBe(true);
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('undo and redo of the change ask nothing', async () => {
    open();
    fireEvent.change(await pick(), { target: { value: 'household' } });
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
  });

  it('a row that is not reconciled changes at once, as before', async () => {
    open();
    fireEvent.change(await within(await rowOf(/^Select EFTPOS 4471 Bayside News/)).findByRole('combobox'), { target: { value: 'household' } });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(screen.queryByRole('alertdialog')).toBeNull();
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
    await asked();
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
    await asked();
    clickTwice((await rowOf(/^Select Coastline Fuel/)).cells[3] as HTMLElement);
    fireEvent.click(screen.getByRole('button', { name: 'Add transaction' }));
    expect(document.querySelectorAll('tr.editing')).toHaveLength(0);
    fireEvent.click(within(ask()).getByRole('button', { name: 'Cancel' }));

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
    await asked();
    const handled = () => { const ev = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }); ev.preventDefault(); document.body.dispatchEvent(ev); };
    handled();
    await idle();
    expect(writes).toHaveLength(0);
    expect(ask()).toBeTruthy();
    fireEvent.click(within(ask()).getByRole('button', { name: 'Cancel' }));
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
    await asked();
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
    await asked();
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
    fireEvent.click(within(await asked()).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Select Harvest Lane Grocer, −\$184\.20/));
  });

  it('Cancel leaves the selection bar’s chosen category as it was', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    fireEvent.click(within(await asked()).getByRole('button', { name: 'Cancel' }));
    await idle();
    expect((screen.getByRole('combobox', { name: 'New category for the selected transactions' }) as HTMLSelectElement).value).toBe('household');
    // An answer then leaves the bar's category step, as an Apply that did not ask does.
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    await waitFor(() => expect(screen.queryByRole('combobox', { name: 'New category for the selected transactions' })).toBeNull());
  });
});

// "Move past allocations too?" (owner, 5 December 2026; SPEC 4.4), from the server's preview.
describe('the allocations question in the bar above the list', () => {
  const tick = async (name: RegExp) => fireEvent.click(await screen.findByRole('checkbox', { name }));
  const apply = async (category: string) => {
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: category } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
  };
  const moves = () => screen.findByRole('alertdialog', { name: MOVE_ALLOCATIONS_TEXT.question });

  it('names each past month’s moves in the server’s figures and sends them with Yes', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await tick(/^Select Coastline Fuel/);
    await apply('household');
    const q = await moves();
    expect(q.textContent).toContain('November 2026: $184.20 from Groceries, $184.20 to Household.');
    expect(document.activeElement?.textContent).toBe(MOVE_ALLOCATIONS_TEXT.yes);
    expect(writes).toHaveLength(0);
    fireEvent.click(within(q).getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.yes }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ action: 'setCategory', categoryId: 'household', moveAllocations: true });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/Allocations moved with them\.$/));
  });

  it('Cancel and Escape send nothing; a double click on Yes answers nothing; Undo waits for the answer', async () => {
    open();
    await tick(/^Select Harvest Lane Grocer, −\$184\.20/);
    await apply('household');
    fireEvent.click(within(await moves()).getByRole('button', { name: 'Cancel' }));
    await idle();
    expect(writes).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    const q = await moves();
    expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('title')).toContain('Answer the question above the list first');
    fireEvent.click(within(q).getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.yes }), { detail: 2 });
    expect(fireEvent.keyDown(within(q).getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.yes }), { key: 'Enter', repeat: true })).toBe(false);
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
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ moveAllocations: false });
    expect(screen.queryByRole('alertdialog', { name: MOVE_ALLOCATIONS_TEXT.question })).toBeNull();
    await waitFor(() => expect(toast()).toBe('1 changed. November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.'));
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
// as `isIncome: true`.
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

});

// A change to Unallocated on reconciled rows asks nothing because they are reconciled (owner, 8 December 2026).
describe('the selection bar’s Change category to Unallocated on reconciled rows', () => {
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

});
