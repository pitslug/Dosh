import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetMonth, Scale } from '../../api/types';
import { budgetViewKey } from '../../budgets/paths';

// The whole app against the invented server (owner, 2 December 2026: the Now and Plan boxes are the funding buttons;
// mockups/buffer.html, state weekly). Today is Thursday 10 December 2026; weeks are counted by Friday.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);

function open(scale: Scale = 'month', month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale, mode: 'now', layout: 'list' }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
async function select(name: string) {
  fireEvent.click(await screen.findByText(name, { selector: 'td.name' }));
  return screen.findByRole('complementary', { name: `About ${name}` });
}
const undoButton = () => screen.getByRole('button', { name: 'Undo' });

describe('the Now box', () => {
  it('follows the view: this week, this fortnight, this month at Month and at Year, and sends the read’s month and scale', async () => {
    // Household: 150.00 a month in four weekly shares of 37.50. With nothing allocated the week (Fridays 4 and 11) is 75.00.
    await home().setAllocation('2026-12', 'household', 0);
    const cases: [Scale, string, string, Scale][] = [
      ['week', 'Now, this week', 'Fund this week: $75.00', 'week'],
      ['fortnight', 'Now, this fortnight', 'Fund this fortnight: $112.50', 'fortnight'],
      ['month', 'Now, this month', 'Fund this month: $150.00', 'month'],
      ['year', 'Now, this month', 'Fund this month: $150.00', 'year'],
    ];
    for (const [scale, label, name, sent] of cases) {
      const spy = vi.spyOn(home(), 'fundPeriod');
      open(scale);
      const panel = await select('Household');
      const box = await within(panel).findByRole('button', { name });
      expect(box.textContent).toContain(label);
      expect(box.textContent).toContain('Fund →');
      fireEvent.click(box);
      await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', { categoryId: 'household', scale: sent, to: 'needed' }, 'now'));
      spy.mockRestore();
      cleanup();
      await home().setAllocation('2026-12', 'household', 0);
    }
  });

  it('says what it adds when that differs from the figure shown, and reads ✓ Funded once it adds nothing', async () => {
    open();
    const panel = await select('Household');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $150.00, adds $50.00' });
    fireEvent.click(box);
    const done = await within(panel).findByRole('button', { name: 'Fund this month: $150.00, funded' });
    expect(done.getAttribute('aria-disabled')).toBe('true');
    expect(done.textContent).toContain('✓ Funded');
  });

  it('does nothing when it adds nothing', async () => {
    const spy = vi.spyOn(home(), 'fundPeriod');
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $1,600.00, funded' });
    expect(box.getAttribute('aria-disabled')).toBe('true');
    expect(box.textContent).toContain('✓ Funded');
    fireEvent.click(box);
    expect(spy).not.toHaveBeenCalled();
  });

  it('records one undo step per press, and Undo puts the allocation back', async () => {
    open();
    const panel = await select('Household');
    fireEvent.click(await within(panel).findByRole('button', { name: 'Fund this month: $150.00, adds $50.00' }));
    await waitFor(() => expect(undoButton().title).toBe('Undo added $50.00 to Household in December (Ctrl+Z)'));
    fireEvent.click(undoButton());
    expect(await within(panel).findByRole('button', { name: 'Fund this month: $150.00, adds $50.00' })).toBeTruthy();
  });

  it('sends once for a held Enter and once for a double click', async () => {
    const spy = vi.spyOn(home(), 'fundPeriod');
    open();
    const panel = await select('Household');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $150.00, adds $50.00' });
    // A held Enter repeats; the repeat's default is stopped, so it never presses the box.
    expect(fireEvent.keyDown(box, { key: 'Enter', repeat: true })).toBe(false);
    expect(spy).not.toHaveBeenCalled();
    act(() => { fireEvent.click(box); fireEvent.click(box); });
    await within(panel).findByRole('button', { name: 'Fund this month: $150.00, funded' });
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('names both months in its name, title and toast when the period crosses the month’s end', async () => {
    const original = home().getBudget.bind(home());
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => {
      const month = await original(m, s, mode);
      for (const g of month.groups) for (const c of g.categories) {
        if (c.id === 'household' && c.funding) {
          c.funding = { ...c.funding, periodAddCents: 7500, periodParts: [{ month: '2026-12', addCents: 5000 }, { month: '2027-01', addCents: 2500 }] };
        }
      }
      return month;
    });
    open();
    const panel = await select('Household');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $150.00, adds $75.00 ($50.00 to December, $25.00 to January)' });
    expect(box.title).toBe('$50.00 to December, $25.00 to January');
    vi.spyOn(home(), 'fundPeriod').mockImplementation(async (m) => ({
      allocatedCents: 7500, parts: [{ month: '2026-12', addCents: 5000 }, { month: '2027-01', addCents: 2500 }], undoStepId: null, month: await original(m, 'month', 'now'),
    }));
    fireEvent.click(box);
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Household: added $75.00 ($50.00 to December, $25.00 to January)'));
  });

  it('goes to the budget and month of the figures on screen, not the address', async () => {
    const original = home().getBudget.bind(home());
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => ({ ...(await original(m, s, mode)), budgetId: FIXTURE_SECOND_BUDGET_ID }));
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const toTrial = vi.spyOn(trial, 'fundPeriod').mockImplementation(async () => ({
      allocatedCents: 0, parts: [], undoStepId: null, month: await original('2026-12', 'month', 'now') as BudgetMonth,
    }));
    const toHome = vi.spyOn(home(), 'fundPeriod');
    open();
    const panel = await select('Household');
    fireEvent.click(await within(panel).findByRole('button', { name: 'Fund this month: $150.00, adds $50.00' }));
    await waitFor(() => expect(toTrial).toHaveBeenCalledWith('2026-12', { categoryId: 'household', scale: 'month', to: 'needed' }, 'now'));
    expect(toHome).not.toHaveBeenCalled();
  });
});

describe('the Plan box', () => {
  it('funds a weekly Need to Plan, saying what it adds', async () => {
    const spy = vi.spyOn(home(), 'fundPeriod');
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund to Plan: $1,733.33, adds $133.33' });
    expect(box.textContent).toContain('Plan, a month');
    expect(fireEvent.keyDown(box, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(box);
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', { categoryId: 'groceries', scale: 'month', to: 'plan' }, 'now'));
    expect(await within(panel).findByRole('button', { name: 'Fund to Plan: $1,733.33, funded' })).toBeTruthy();
  });

  it('is the plain figure at Year, where the read has no month Plan figure to fund to', async () => {
    open('year');
    const panel = await select('Groceries');
    await within(panel).findByRole('button', { name: /^Fund this month/ });
    expect(within(panel).queryByRole('button', { name: /^Fund to Plan/ })).toBeNull();
    expect(panel.querySelector('.pair .p')?.textContent).toMatch(/^Plan, a year\$/);
  });

  it('is a button for a fortnightly Need too, with the hint beneath the pair', async () => {
    open();
    const panel = await select('Cleaner');
    expect(await within(panel).findByRole('button', { name: /^Fund to Plan: \$260\.00/ })).toBeTruthy();
    expect(within(panel).getByText('Plan’s extra carries over in Cleaner for the long months.')).toBeTruthy();
  });

  it('is the plain figure for a monthly Need and a need by a date, with no hint', async () => {
    open();
    for (const name of ['Household', 'Council rates']) {
      const panel = await select(name);
      await within(panel).findByRole('button', { name: /^Fund this month/ });
      expect(within(panel).queryByRole('button', { name: /^Fund to Plan/ })).toBeNull();
      expect(panel.querySelector('.pair .p')?.textContent).toMatch(/^Plan, a month\$/);
      expect(within(panel).queryByText(/carries over in/)).toBeNull();
    }
  });
});
