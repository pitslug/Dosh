import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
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
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { BudgetPage } = await import('./BudgetPage');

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
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
          <Routes><Route path="/b/:budgetId/budget" element={<InBudget />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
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

afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

describe('the explain panel for a need by a date', () => {
  it('shows "Due" and the assigned sentence from the server fields, and nothing about paying', async () => {
    open();
    const about = await explain('Electricity');
    expect(about.getByText(/Due 19 January/)).toBeTruthy();
    expect(about.getByText('$280.00 of $420.00 assigned towards 19 January; 2 months left, this one included.')).toBeTruthy();
    expect(about.queryByText(/Paid up to/)).toBeNull();
    expect(about.queryByText(/Next due/)).toBeNull();
  });

  it('shows the January row’s due date, never the next due date, while today is in December', async () => {
    serveBill('power', { nextDue: '2026-12-15', dueDate: '2027-01-19', assignedCents: 42000, targetCents: 42000, monthsLeft: 1 });
    open('2027-01');
    const about = await explain('Electricity');
    expect(about.getByText(/Due 19 January/)).toBeTruthy();
    expect(about.getByText('$420.00 of $420.00 assigned towards 19 January; 1 month left, this one included.')).toBeTruthy();
    expect(about.queryByText(/15 December/)).toBeNull();
  });

  it('takes the figures as sent and works none of them out', async () => {
    serveBill('power', { assignedCents: 12345, targetCents: 99900, monthsLeft: 7, dueCount: 3, dueDate: '2026-12-04' });
    open();
    const about = await explain('Electricity');
    expect(about.getByText('$123.45 of $999.00 assigned towards 3 dates in December; 7 months left, this one included.')).toBeTruthy();
  });
});

describe('the need window', () => {
  it('offers an amount by a date with both modes and no account', async () => {
    open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    // A need by a date draws its form once its scheduled item has been read afresh.
    await screen.findByRole('button', { name: 'Save' });
    const dialog = within(screen.getByRole('dialog', { name: 'What Electricity needs' }));
    const kind = dialog.getByLabelText('Needed') as HTMLSelectElement;
    expect(Array.from(kind.options).map((o) => o.textContent)).toContain('An amount by a date');
    expect(kind.value).toBe('bill');
    expect(dialog.queryByText(/Usually paid from/)).toBeNull();
    expect(dialog.queryByText(/bill/i)).toBeNull();
    expect((dialog.getByRole('radio', { name: /Top up to this amount/ }) as HTMLInputElement).checked).toBe(true);
    expect(dialog.getByRole('radio', { name: /Set aside this much every time/ })).toBeTruthy();
    expect(dialog.getByText('Money left over when a new cycle starts counts towards it.')).toBeTruthy();
    expect(dialog.getByText('Asks for the full amount every cycle, whatever is left over.')).toBeTruthy();
    expect(dialog.getByText(/Active \(an inactive need asks for nothing\)/)).toBeTruthy();
  });

  it('sends the mode chosen for an amount by a date', async () => {
    const update = vi.spyOn(home(), 'updateScheduledItem');
    open();
    const about = await explain('Electricity');
    fireEvent.click(about.getByRole('button', { name: 'Set Needs' }));
    await screen.findByRole('button', { name: 'Save' });
    const dialog = within(screen.getByRole('dialog', { name: 'What Electricity needs' }));
    fireEvent.click(dialog.getByRole('radio', { name: /Set aside this much every time/ }));
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));
    await vi.waitFor(() => expect(update).toHaveBeenCalled());
    const body = must(update.mock.calls[0])[1];
    expect(body.mode).toBe('setAside');
    expect('accountId' in body).toBe(false);
  });
});
