import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetBill, BudgetCategory, BudgetMonth } from '../../api/types';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { budgetViewKey } from '../../budgets/paths';
import { BudgetScope } from '../../budgets/scope';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';

// A need by a date on the budget page (SPEC 4.15), against the invented fixtures (today is 10 December 2026).
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key) => Reflect.get(holder.api ?? {}, key) as unknown }) as Api;
  return { ...real, api };
});

const { BudgetPage } = await import('./BudgetPage');
const { ApiError } = await import('../../api/api');
const { createFixtureApi } = await import('../../api/fixtures');

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
const home = () => must(holder.api).forBudget(FIXTURE_BUDGET_ID);

function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetPage /></BudgetScope.Provider>;
}

function open(month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout: 'list' }));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
          <Routes><Route path="/b/:budgetId/budget" element={<InBudget />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
  return qc;
}

/** Replaces one category's `bill` in every month the page asks for, so the page can only show what the server sent. */
function serveBill(categoryId: string, bill: Partial<BudgetBill>) {
  const original = home().getBudget.bind(home());
  const swap = (c: BudgetCategory): BudgetCategory => ({
    ...c, bill: c.id === categoryId && c.bill ? { ...c.bill, ...bill } : c.bill, items: c.items.map(swap),
  });
  return vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode): Promise<BudgetMonth> => {
    const month = await original(m, s, mode);
    return { ...month, groups: month.groups.map((g) => ({ ...g, categories: g.categories.map(swap) })) };
  });
}

async function explain(name: string) {
  const table = await screen.findByRole('region', { name: 'Categories' });
  fireEvent.click(await within(table).findByText(name));
  return within(await screen.findByRole('complementary', { name: `About ${name}` }));
}

// Every test has a fixture server of its own.
beforeEach(() => { holder.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

describe('the explain panel for a need by a date', () => {
  it('shows "Due" and the assigned sentence from the server fields, and nothing about paying', async () => {
    open();
    const about = await explain('Electricity');
    expect(about.getByText(/Due 19 January/)).toBeTruthy();
    expect(about.getByText('$280.00 of $420.00 counted towards 19 January; 2 months left, this one included.')).toBeTruthy();
    expect(about.queryByText(/Paid up to/)).toBeNull();
    expect(about.queryByText(/Next due/)).toBeNull();
  });

  it('shows the January row’s due date, never the next due date, while today is in December', async () => {
    serveBill('power', { nextDue: '2026-12-15', dueDate: '2027-01-19', assignedCents: 42000, targetCents: 42000, monthsLeft: 1 });
    open('2027-01');
    const about = await explain('Electricity');
    expect(about.getByText(/Due 19 January/)).toBeTruthy();
    expect(about.getByText('$420.00 of $420.00 counted towards 19 January; 1 month left, this one included.')).toBeTruthy();
    expect(about.queryByText(/15 December/)).toBeNull();
  });

  it('takes the figures as sent and works none of them out', async () => {
    serveBill('power', { assignedCents: 12345, targetCents: 99900, monthsLeft: 7, dueCount: 3, dueDate: '2026-12-04' });
    open();
    const about = await explain('Electricity');
    expect(about.getByText('$123.45 of $999.00 counted towards 3 dates in December; 7 months left, this one included.')).toBeTruthy();
  });
});

describe('the need window', () => {
  it('opens from Set Needs on its one read, with both modes and nothing about an account or a bill', async () => {
    const read = vi.spyOn(home(), 'getNeed');
    open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    await screen.findByRole('button', { name: 'Save' });
    expect(read).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledWith('power');
    const dialog = within(screen.getByRole('dialog', { name: 'What Electricity needs' }));
    const kind = dialog.getByLabelText<HTMLSelectElement>('Needed');
    expect(kind.value).toBe('byDate');
    expect(dialog.queryByText(/Usually paid from/)).toBeNull();
    expect(dialog.queryByText(/bill/i)).toBeNull();
    expect(dialog.getByRole<HTMLInputElement>('radio', { name: /Top up to this amount/ }).checked).toBe(true);
    expect(dialog.getByText("Money on this line counts towards it. If it leaves early on, it's asked for again.")).toBeTruthy();
    expect(dialog.getByText('Left-over money is kept; every cycle asks for the full amount.')).toBeTruthy();
  });

  it('says what top up counts for the repeat chosen, and warns only for a repeat longer than a month', async () => {
    // docs/SPEC.md 4.15 "The half-way date": a repeat longer than a month turns half-way between its dates; a one-off counts
    // the money on its line; a monthly repeat counts what is left over. Set aside's words never change and never warn.
    const LONG = "Money on this line counts towards it. If it leaves early on, it's asked for again.";
    const WARNING = "Top up works when it's paid regularly, close to its date. If it isn't, choose Set aside or set the date to when you pay it.";
    open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    await screen.findByRole('button', { name: 'Save' });
    const dialog = within(screen.getByRole('dialog', { name: 'What Electricity needs' }));
    const repeats = dialog.getByLabelText<HTMLSelectElement>('Repeats');
    const topUpHint = () => dialog.getByRole('radio', { name: /Top up to this amount/ }).getAttribute('aria-describedby') ?? '';
    const hintText = () => document.getElementById(topUpHint())?.textContent;
    const warned = () => dialog.queryByText(WARNING) !== null;
    for (const [repeat, words, warns] of [
      ['m3', LONG, true], ['m6', LONG, true], ['m12', LONG, true], ['custom', LONG, true],
      ['m1', 'Left-over money counts towards it.', false], ['once', 'Money on this line counts towards it.', false],
    ] as const) {
      fireEvent.change(repeats, { target: { value: repeat } });
      expect(hintText(), repeat).toBe(words);
      expect(warned(), repeat).toBe(warns);
    }
    fireEvent.change(repeats, { target: { value: 'custom' } });
    fireEvent.change(dialog.getByLabelText('Months apart'), { target: { value: '1' } });
    expect(hintText()).toBe('Left-over money counts towards it.');
    expect(warned()).toBe(false);
    fireEvent.change(dialog.getByLabelText('Months apart'), { target: { value: '4' } });
    expect(warned()).toBe(true);
    fireEvent.click(dialog.getByRole('radio', { name: /Set aside this much every time/ }));
    expect(warned()).toBe(false);
    expect(dialog.getByText('Left-over money is kept; every cycle asks for the full amount.')).toBeTruthy();
  });

  it('sends the mode chosen in its one PUT, and refreshes the page', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    const reads = vi.spyOn(home(), 'getBudget');
    open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    await screen.findByRole('button', { name: 'Save' });
    const before = reads.mock.calls.length;
    const dialog = within(screen.getByRole('dialog', { name: 'What Electricity needs' }));
    fireEvent.click(dialog.getByRole('radio', { name: /Set aside this much every time/ }));
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    await vi.waitFor(() => expect(screen.queryByRole('dialog', { name: 'What Electricity needs' })).toBeNull());
    expect(put).toHaveBeenCalledTimes(1);
    expect(must(put.mock.calls[0])[1]).toMatchObject({ kind: 'byDate', mode: 'setAside' });
    expect(reads.mock.calls.length).toBeGreaterThan(before);
  });
});

describe('the page around an open need window', () => {
  it('keeps the window and its typed values when a refresh of the page fails while it is open', async () => {
    const original = home().getBudget.bind(home());
    let failReads = false;
    vi.spyOn(home(), 'getBudget').mockImplementation((m, s, mode) => (failReads ? Promise.reject(new Error('The server could not read the budget.')) : original(m, s, mode)));
    const qc = open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    await screen.findByRole('button', { name: 'Save' });
    fireEvent.change(screen.getByLabelText('Amount'), { target: { value: '455' } });
    failReads = true;
    await act(() => qc.invalidateQueries());
    expect(await screen.findByText('The server could not read the budget.')).toBeTruthy();
    expect(screen.getByRole('dialog', { name: 'What Electricity needs' })).toBeTruthy();
    expect(screen.getByLabelText<HTMLInputElement>('Amount').value).toBe('455');
    failReads = false;
  });

  it('keeps the window, its typed values and the refusal when Save is refused, and sends nothing more', async () => {
    const put = vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    const read = vi.spyOn(home(), 'getNeed');
    open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    await screen.findByRole('button', { name: 'Save' });
    fireEvent.change(screen.getByLabelText('Amount'), { target: { value: '455' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('This change clashed with another change made at the same time. Nothing was saved; try again.')).toBeTruthy();
    await new Promise((r) => setTimeout(r, 300));
    expect(put).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText<HTMLInputElement>('Amount').value).toBe('455');
  });
});
