import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { ToastProvider } from '../../ui/Toast';

// The page runs against the invented fixtures (December 2026), as `npm run dev:fixtures` does.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { BudgetPage } = await import('./BudgetPage');

function open(layout: 'list' | 'runway' | 'board', extra: Record<string, string> = {}) {
  localStorage.setItem('budget-view', JSON.stringify({ scale: 'month', mode: 'now', layout, ...extra }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider>
        <MemoryRouter initialEntries={['/budget?month=2026-12']}>
          <Routes><Route path="/budget" element={<BudgetPage />} /></Routes>
        </MemoryRouter>
      </ToastProvider>
    </QueryClientProvider>,
  );
}

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}

const panel = (name: string) => screen.findByRole('complementary', { name: `About ${name}` });

function phone(matches: boolean) {
  window.matchMedia = ((query: string) => ({
    matches: matches && query === '(max-width: 760px)', media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}

beforeEach(() => phone(false));
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the List layout', () => {
  it('shows a row per category from the fixture month, and selecting one opens the explain panel', async () => {
    open('list');
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(within(table).getByText('Council rates')).toBeTruthy();
    expect(within(table).getByText('Electricity')).toBeTruthy();
    fireEvent.click(within(table).getByText('Council rates'));
    expect(await panel('Council rates')).toBeTruthy();
  });
});

describe('the Board layout', () => {
  it('shows a tile per top-level category, line items inside their parent tile, and the group totals', async () => {
    open('board');
    const board = await screen.findByRole('region', { name: 'Categories' });
    expect(board.className).toBe('board');
    const tiles = within(board).getAllByRole('button', { pressed: false }).concat(within(board).queryAllByRole('button', { pressed: true }));
    const names = tiles.map((t) => t.querySelector('span')?.textContent);
    expect(names).toEqual(expect.arrayContaining(['Utilities', 'Council rates', 'Groceries', 'Eating out', 'Home loan repayment', 'Rainy day']));
    const utilities = tiles.find((t) => t.querySelector('span')?.textContent === 'Utilities');
    expect(utilities?.className).toContain('wide');
    expect(within(must(utilities)).getByText('Electricity')).toBeTruthy();
    // Eating out is overspent: the tile takes the overspent colour.
    expect(tiles.find((t) => t.querySelector('span')?.textContent === 'Eating out')?.className).toContain('over');
    expect(within(board).getByRole('heading', { name: /^Living/ }).textContent).toContain('available');
  });

  it('opens the same explain panel, with funding options, when a tile is selected', async () => {
    open('board');
    const board = await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(board).getByText('Household'));
    const about = await panel('Household');
    expect(within(about).getByRole('button', { name: 'Fund to Needed: $50.00' })).toBeTruthy();
    expect(within(board).getByText('Household').closest('button')?.getAttribute('aria-pressed')).toBe('true');
  });

  it('saves a funding choice to the month on screen through the shared allocation', async () => {
    open('board');
    const spy = vi.spyOn(must(holder.api), 'setAllocation');
    const board = await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(within(board).getByText('Household'));
    fireEvent.click(within(await panel('Household')).getByRole('button', { name: 'Fund to Needed: $50.00' }));
    expect(spy).toHaveBeenCalledWith('2026-12', 'household', 15000, 'month', 'now');
  });

  it('is what a phone shows, whatever layout was chosen, with no layout switch', async () => {
    phone(true);
    open('runway');
    const board = await screen.findByRole('region', { name: 'Categories' });
    expect(board.className).toBe('board');
    expect(screen.queryByRole('group', { name: 'Layout' })).toBeNull();
    expect(screen.queryByRole('region', { name: 'Runway' })).toBeNull();
  });
});

describe('the Runway layout', () => {
  it('shows the server periods across the page, pay coming in, and a row per category', async () => {
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Pay coming in')).toBeTruthy());
    const heads = within(runway).getAllByRole('columnheader').map((h) => h.textContent);
    expect(heads.slice(2, 4)).toEqual(['Dec 2026Pay', 'Jan 2027Pay']);
    const groceries = must(within(runway).getByText('Groceries').closest('tr'));
    // December 2026 has four Fridays: $1,600 falls due, and Groceries holds $1,167, so it is not yet covered.
    expect(groceries.querySelectorAll('td.cell')[0]?.textContent).toBe('$1,600');
    expect(groceries.querySelectorAll('td.cell')[0]?.className).toBe('cell');
    const gas = must(within(runway).getByText('Gas').closest('tr'));
    expect(gas.querySelectorAll('td.cell')[0]?.className).toBe('cell full due');
    expect(within(runway).getByText(/Funded-ahead line, Thu, 21 Jan/)).toBeTruthy();
  });

  it('opens the explain panel when a row is selected', async () => {
    open('runway');
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(within(runway).getByText('Council rates')).toBeTruthy());
    fireEvent.click(within(runway).getByText('Council rates'));
    expect(await panel('Council rates')).toBeTruthy();
  });

  it('fills every column with the server’s averaged figure in Plan', async () => {
    open('runway', { mode: 'plan' });
    const runway = await screen.findByRole('region', { name: 'Runway' });
    await waitFor(() => expect(must(within(runway).getByText('Groceries').closest('tr')).querySelector('td.cell')?.textContent).toBe('$1,733'));
    expect(within(runway).getByText(/Every column is the same averaged amount/)).toBeTruthy();
  });
});

describe('the layout switch', () => {
  it('moves between the three layouts and remembers the choice', async () => {
    open('list');
    const sw = await screen.findByRole('group', { name: 'Layout' });
    expect(within(sw).getAllByRole('button').map((b) => b.textContent)).toEqual(['List', 'Runway', 'Board']);
    fireEvent.click(within(sw).getByRole('button', { name: 'Board' }));
    expect((await screen.findByRole('region', { name: 'Categories' })).className).toBe('board');
    expect(JSON.parse(localStorage.getItem('budget-view') ?? '{}')).toMatchObject({ layout: 'board' });
  });
});
