import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { budgetViewKey } from '../../budgets/paths';
import { BudgetScope } from '../../budgets/scope';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';

// Plan belongs to the List layout alone (owner, 21 December 2026): the Runway and the Board always show Now, have no
// Now, Plan switch, and never read or write in Plan; the stored choice is kept, so List shows it again.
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
const VIEW_KEY = budgetViewKey(FIXTURE_BUDGET_ID);
const stored = () => JSON.parse(localStorage.getItem(VIEW_KEY) ?? '{}') as { mode?: string; layout?: string };

function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetPage /></BudgetScope.Provider>;
}

function open(layout: 'list' | 'runway' | 'board', mode: 'now' | 'plan') {
  localStorage.setItem(VIEW_KEY, JSON.stringify({ mode, layout }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
          <Routes><Route path="/b/:budgetId/budget" element={<InBudget />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
}

const modeSwitch = () => screen.queryByRole('group', { name: 'Mode' });
const layoutSwitch = () => screen.findByRole('group', { name: 'Layout' });

beforeEach(() => {
  window.matchMedia = ((query: string) => ({
    matches: false, media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined,
    addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
});
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

describe('Plan on the budget page belongs to the List layout alone', () => {
  it('offers the Now, Plan switch on the List', async () => {
    open('list', 'plan');
    await screen.findByRole('region', { name: 'Categories' });
    expect(within(must(modeSwitch())).getByRole('button', { name: 'Plan' }).getAttribute('aria-pressed')).toBe('true');
    expect(document.querySelector('.modebar')).not.toBeNull();
    expect(document.body.classList.contains('plan')).toBe(true);
  });

  for (const layout of ['runway', 'board'] as const) {
    it(`has no Now, Plan switch and no Plan band on the ${layout}, with Plan stored`, async () => {
      open(layout, 'plan');
      await layoutSwitch();
      await screen.findByRole('region', { name: layout === 'runway' ? 'Runway' : 'Categories' });
      expect(modeSwitch()).toBeNull();
      expect(screen.queryByRole('button', { name: 'Plan' })).toBeNull();
      expect(document.querySelector('.modebar')).toBeNull();
      expect(document.body.classList.contains('plan')).toBe(false);
      // Now's line beside the month is there instead.
      expect(document.querySelector('.subline')?.textContent).toMatch(/^4 Fridays in December\./);
    });

    it(`reads the month in Now only on the ${layout}, with Plan stored`, async () => {
      const getBudget = vi.spyOn(home(), 'getBudget');
      open(layout, 'plan');
      await screen.findByRole('region', { name: layout === 'runway' ? 'Runway' : 'Categories' });
      await waitFor(() => expect(getBudget).toHaveBeenCalled());
      expect(getBudget.mock.calls.every(([, , mode]) => mode === 'now')).toBe(true);
    });

    it(`sends Now with a write from the ${layout}, with Plan stored`, async () => {
      // Held unanswered, so the shared fixture server's allocations stay as they are.
      const fundAll = vi.spyOn(home(), 'fundUnderfunded').mockImplementation(() => new Promise(() => undefined));
      open(layout, 'plan');
      await screen.findByRole('region', { name: layout === 'runway' ? 'Runway' : 'Categories' });
      fireEvent.click(within(await screen.findByRole('region', { name: 'Headline figures' })).getByRole('button', { name: 'Fund it' }));
      fireEvent.keyDown(within(await screen.findByRole('dialog', { name: /^Fund / })).getByRole('listbox'), { key: 'Enter' });
      await waitFor(() => expect(fundAll).toHaveBeenCalled());
      expect(fundAll.mock.calls.every((c) => c[3] === 'now')).toBe(true);
    });
  }

  it('shows Now’s figures on the Runway with Plan stored: what falls due, and the pays as they land', async () => {
    open('runway', 'plan');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Pay coming in')).toBeTruthy());
    expect(within(runway).getByText('Money is there')).toBeTruthy();
    expect(within(runway).queryByText(/Averaged amount a week/)).toBeNull();
    // Electricity's $420 falls due in the week of 18 January, uncovered: Now's gap, never a Plan average.
    const power = must(within(runway).getByText('Electricity').closest('tr')).querySelectorAll('td.cell');
    expect(power[6]?.className).toBe('cell due gap');
  });

  it('shows Now’s line on the Board’s tiles with Plan stored, never an average', async () => {
    open('board', 'plan');
    const board = await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(board.querySelectorAll('button.tile').length).toBeGreaterThan(0));
    expect(within(board).queryByText(/^Averages /)).toBeNull();
    expect(within(board).getAllByText(/ of \$[\d,.]+ needed$/).length).toBeGreaterThan(0);
  });

  it('keeps the stored Plan while the Runway shows Now, and the List shows Plan again', async () => {
    open('list', 'plan');
    await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(await layoutSwitch()).getByRole('button', { name: 'Runway' }));
    await screen.findByRole('region', { name: 'Runway' });
    expect(modeSwitch()).toBeNull();
    expect(document.querySelector('.modebar')).toBeNull();
    await waitFor(() => expect(stored()).toMatchObject({ layout: 'runway', mode: 'plan' }));
    fireEvent.click(within(await layoutSwitch()).getByRole('button', { name: 'List' }));
    await screen.findByRole('region', { name: 'Categories' });
    expect(within(must(modeSwitch())).getByRole('button', { name: 'Plan' }).getAttribute('aria-pressed')).toBe('true');
    await waitFor(() => expect(document.querySelector('.modebar')).not.toBeNull());
    expect(stored()).toMatchObject({ layout: 'list', mode: 'plan' });
  });
});
