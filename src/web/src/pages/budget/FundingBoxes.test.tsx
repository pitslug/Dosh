import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetCategory, BudgetMonth } from '../../api/types';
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

/** stored is an old view preference's scale: the page ignores it (the table is the month only). */
function open(stored = 'month', month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: stored, mode: 'now', layout: 'list' }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
async function select(name: string) {
  fireEvent.click(await screen.findByText(name, { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement));
  return screen.findByRole('complementary', { name: `About ${name}` });
}
const undoButton = () => screen.getByRole('button', { name: 'Undo' });

describe('the Now box', () => {
  it('reads Now, this month and funds the month, whatever scale was stored before', async () => {
    await home().setAllocation('2026-12', 'household', 0);
    const spy = vi.spyOn(home(), 'fundPeriod');
    open('week');
    const panel = await select('Household');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $150.00' });
    expect(box.textContent).toContain('Now, this month');
    expect(box.textContent).toContain('Fund →');
    fireEvent.click(box);
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', { categoryId: 'household', scale: 'month', to: 'needed' }, 'now'));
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

  /** Groceries as the server would send it with the month's allocation and the Now box's add set to these figures. */
  function groceriesNow(allocatedCents: number, periodAddCents: number) {
    const original = home().getBudget.bind(home());
    const change = (c: BudgetCategory): BudgetCategory => (c.id !== 'groceries' || !c.funding ? { ...c, items: c.items.map(change) }
      : { ...c, figures: { ...c.figures, allocatedCents }, funding: { ...c.funding, periodAddCents, periodParts: [] } });
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => {
      const b = await original(m, s, mode);
      return { ...b, groups: b.groups.map((g) => ({ ...g, categories: g.categories.map(change) })) };
    });
  }

  it('reads Covered, not Funded, when nothing is left to add and nothing is allocated this month (owner, 4 December 2026)', async () => {
    groceriesNow(0, 0);
    const spy = vi.spyOn(home(), 'fundPeriod');
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $1,600.00, covered' });
    expect(box.getAttribute('aria-disabled')).toBe('true');
    expect(box.querySelector('.act')?.textContent).toBe('Covered');
    expect(box.textContent).not.toContain('✓');
    fireEvent.click(box);
    expect(spy).not.toHaveBeenCalled();
  });

  it('reads Covered when the allocation this month is below zero and nothing is left to add', async () => {
    groceriesNow(-5000, 0);
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $1,600.00, covered' });
    expect(box.querySelector('.act')?.textContent).toBe('Covered');
  });

  it('keeps the Funded tick only when an allocation did it', async () => {
    groceriesNow(1, 0);
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund this month: $1,600.00, funded' });
    expect(box.querySelector('.act')?.textContent).toBe('✓ Funded');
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
    // The box shows what pressing it gives (owner, 3 December 2026): the server's planFundCents, the Plan rounded up for
    // funding, 1,733.34, and adds that less the 1,600.00 allocated. The Plan column's average, 1,733.33, is not it.
    const box = await within(panel).findByRole('button', { name: 'Fund to Plan: $1,733.34, adds $133.34' });
    expect(box.textContent).toContain('$1,733.34');
    expect(box.textContent).toContain('Plan, a month');
    expect(fireEvent.keyDown(box, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(box);
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', { categoryId: 'groceries', scale: 'month', to: 'plan' }, 'now'));
    expect(await within(panel).findByRole('button', { name: 'Fund to Plan: $1,733.34, funded' })).toBeTruthy();
  });

  /** Groceries as the server would send it with the month's allocation and the Plan box's add set to these figures. */
  function groceriesWith(allocatedCents: number, planAddCents: number) {
    const original = home().getBudget.bind(home());
    const change = (c: BudgetCategory): BudgetCategory => (c.id !== 'groceries' || !c.funding ? { ...c, items: c.items.map(change) }
      : { ...c, figures: { ...c.figures, allocatedCents }, funding: { ...c.funding, planAddCents, planParts: [] } });
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => {
      const b = await original(m, s, mode);
      return { ...b, groups: b.groups.map((g) => ({ ...g, categories: g.categories.map(change) })) };
    });
  }

  it('reads Covered, not Funded, when money held covers Plan with nothing allocated this month (owner, 3 December 2026)', async () => {
    groceriesWith(0, 0);
    const spy = vi.spyOn(home(), 'fundPeriod');
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund to Plan: $1,733.34, covered' });
    expect(box.getAttribute('aria-disabled')).toBe('true');
    expect(box.querySelector('.act')?.textContent).toBe('Covered');
    expect(box.textContent).not.toContain('✓');
    fireEvent.click(box);
    expect(spy).not.toHaveBeenCalled();
  });

  it('keeps the Funded tick when the month has an allocation and Plan adds nothing', async () => {
    groceriesWith(173334, 0);
    open();
    const panel = await select('Groceries');
    const box = await within(panel).findByRole('button', { name: 'Fund to Plan: $1,733.34, funded' });
    expect(box.querySelector('.act')?.textContent).toBe('✓ Funded');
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
