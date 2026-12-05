import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { CategoryMoves, MoveLine } from '../../api/types';

// Each category's list is answered when the test says so, to see what is on screen while one loads.
const pending = vi.hoisted(() => new Map<string, (m: CategoryMoves) => void>());
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const forBudget = (budgetId: string) => ({
    budgetId,
    categoryMoves: (month: string, categoryId: string) => new Promise((resolve) => pending.set(`${month}|${categoryId}`, resolve)),
  });
  return { ...real, api: { forBudget } };
});

const { ChangesThisMonth } = await import('./ChangesThisMonth');

afterEach(() => { cleanup(); pending.clear(); });

const change = (over: Partial<MoveLine>): MoveLine => ({
  line: 'change', id: `mv-${Math.random()}`, at: '2026-12-03T12:00:00Z', kind: 'set', beforeCents: 0, afterCents: 0, deltaCents: 0,
  otherCategoryId: null, otherCategoryName: null, ...over,
});
const unexplained = (line: 'gap' | 'opening', beforeCents: number, afterCents: number): MoveLine => ({
  line, id: null, at: null, kind: null, beforeCents, afterCents, deltaCents: afterCents - beforeCents,
  otherCategoryId: null, otherCategoryName: null,
});

function show(categoryId: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = (id: string) => <QueryClientProvider client={qc}><ChangesThisMonth budgetId="home" month="2026-12" categoryId={id} /></QueryClientProvider>;
  const view = render(ui(categoryId));
  return { rerender: (id: string) => view.rerender(ui(id)) };
}

const answer = async (categoryId: string, lines: MoveLine[]) => {
  await vi.waitFor(() => expect(pending.has(`2026-12|${categoryId}`)).toBe(true));
  pending.get(`2026-12|${categoryId}`)?.({ month: '2026-12', categoryId, allocatedCents: 0, lines });
};

const rows = () => within(screen.getByRole('list', { name: 'Changes this month' })).getAllByRole('listitem').map((li) => li.textContent);

describe('Changes this month', () => {
  it('says each kind of change in its own words, with the signed amount', async () => {
    show('groceries');
    await answer('groceries', [
      change({ kind: 'set', beforeCents: 10_000, afterCents: 45_000, deltaCents: 35_000 }),
      change({ kind: 'movedOut', otherCategoryId: 'fuel', otherCategoryName: 'Fuel', deltaCents: -4_000 }),
      change({ kind: 'movedOut', deltaCents: -1_000 }),
      change({ kind: 'movedIn', otherCategoryId: 'gone', otherCategoryName: null, deltaCents: 2_000 }),
      change({ kind: 'movedIn', otherCategoryId: 'eating', otherCategoryName: 'Eating out', deltaCents: 500 }),
      change({ kind: 'fundedUnderfunded', deltaCents: 30_000 }),
      change({ kind: 'fundedPeriod', deltaCents: 7_000 }),
      change({ kind: 'undone', deltaCents: -7_000 }),
      change({ kind: 'redone', deltaCents: 7_000 }),
      unexplained('gap', 40_000, 35_000),
      unexplained('opening', 0, 30_000),
    ]);
    expect(await screen.findByRole('heading', { name: 'Changes this month' })).toBeTruthy();
    expect(rows()).toEqual([
      '3 DecSet to $450.00+$350.00',
      '3 DecMoved to Fuel−$40.00',
      '3 DecMoved to Unallocated−$10.00',
      '3 DecMoved from a category since deleted+$20.00',
      '3 DecMoved from Eating out+$5.00',
      '3 DecFunded+$300.00',
      '3 DecFunded+$70.00',
      '3 DecUndone−$70.00',
      '3 DecRedone+$70.00',
      'Changed outside this list, from $400.00 to $350.00−$50.00',
      '$300.00 before this list began+$300.00',
    ]);
  });

  it('names the category fund underfunded took the money from, and says what the source gave', async () => {
    show('groceries');
    await answer('groceries', [
      change({ kind: 'fundedUnderfunded', otherCategoryId: 'holiday', otherCategoryName: 'Holiday', deltaCents: 6_000 }),
      change({ kind: 'fundedUnderfunded', otherCategoryId: 'gone', otherCategoryName: null, deltaCents: 1_000 }),
      change({ kind: 'fundedOthers', deltaCents: -7_000 }),
      change({ kind: 'fundedUnderfunded', deltaCents: 2_000 }),
      change({ kind: 'returnedOnHide', deltaCents: -3_000 }),
    ]);
    expect(await screen.findByRole('list', { name: 'Changes this month' })).toBeTruthy();
    expect(rows()).toEqual([
      '3 DecFunded from Holiday+$60.00',
      '3 DecFunded from a category since deleted+$10.00',
      '3 DecUsed to fund underfunded categories−$70.00',
      '3 DecFunded+$20.00',
      '3 DecReturned to Unallocated when hidden−$30.00',
    ]);
  });

  it('says an allocation moved with spending, naming the category on the other side when there is one (SPEC 4.4)', async () => {
    show('groceries');
    await answer('groceries', [
      change({ kind: 'movedWithSpending', otherCategoryId: 'eating', otherCategoryName: 'Eating out', deltaCents: -18_420 }),
      change({ kind: 'movedWithSpending', deltaCents: -4_000 }),
    ]);
    expect(await screen.findByRole('list', { name: 'Changes this month' })).toBeTruthy();
    expect(rows()).toEqual([
      '3 DecMoved with spending, with Eating out−$184.20',
      '3 DecMoved with spending−$40.00',
    ]);
  });

  it('says older changes are not shown, with their total, when the list holds more than it shows', async () => {
    show('groceries');
    await answer('groceries', [
      change({ kind: 'set', beforeCents: 10_000, afterCents: 45_000, deltaCents: 35_000 }),
      { ...unexplained('gap', 0, 10_000), line: 'older' },
    ]);
    expect(await screen.findByRole('list', { name: 'Changes this month' })).toBeTruthy();
    expect(rows()).toEqual(['3 DecSet to $450.00+$350.00', '$100.00 from older changes not shown+$100.00']);
    expect(screen.queryByText(/before this list began/)).toBeNull();
  });

  it('says when nothing is recorded', async () => {
    show('groceries');
    await answer('groceries', []);
    expect(await screen.findByText('No changes recorded for this month.')).toBeTruthy();
  });

  it('never shows another category’s changes while the next category loads', async () => {
    const view = show('groceries');
    await answer('groceries', [change({ kind: 'set', afterCents: 45_000, deltaCents: 45_000 })]);
    await screen.findByText('Set to $450.00');

    view.rerender('fuel');

    expect(screen.getByRole('heading', { name: 'Changes this month' })).toBeTruthy();
    expect(screen.queryByText('Set to $450.00')).toBeNull();
    expect(screen.queryByRole('list', { name: 'Changes this month' })).toBeNull();
    await answer('fuel', [change({ kind: 'fundedPeriod', deltaCents: 7_000 })]);
    expect(await screen.findByText('Funded')).toBeTruthy();
  });
});
