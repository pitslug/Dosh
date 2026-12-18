import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { BudgetScope } from '../../budgets/scope';
import { budgetViewKey, gettingStartedKey } from '../../budgets/paths';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';
import { AddAccount } from '../../shell/editAccount';

// A fixture server of this file's own, since its tests make budgets and write to them.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { BudgetPage } = await import('./BudgetPage');

const must = <T,>(v: T | null | undefined): T => { if (v == null) throw new Error('missing'); return v; };

function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetPage /></BudgetScope.Provider>;
}

const addAccount = vi.fn();

function open(budgetId: string, layout: 'list' | 'runway' | 'board' = 'list') {
  localStorage.setItem(budgetViewKey(budgetId), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } })}>
      <ToastProvider><UndoProvider><AddAccount.Provider value={addAccount}>
        <MemoryRouter initialEntries={[`/b/${budgetId}/budget`]}>
          <Routes>
            <Route path="/b/:budgetId/budget" element={<InBudget />} />
            <Route path="/b/:budgetId/accounts/*" element={<p>Register page</p>} />
          </Routes>
        </MemoryRouter>
      </AddAccount.Provider></UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
}

const card = () => screen.findByRole('region', { name: 'Getting started' });
/** Each step's title, with whether it is done, open or later. */
const steps = (c: HTMLElement) => [...c.querySelectorAll('li.gs-step')].map((li) =>
  `${li.querySelector('b')?.textContent}: ${li.classList.contains('done') ? 'done' : li.classList.contains('next') ? 'next' : 'later'}`);

afterEach(() => { cleanup(); localStorage.clear(); addAccount.mockReset(); });

describe('Getting started', () => {
  it('shows on a new budget above the table, with nothing done and the first step open, in place of the empty note', async () => {
    const fresh = await must(holder.api).createBudget('New to envelopes');
    for (const layout of ['list', 'runway', 'board'] as const) {
      open(fresh.id, layout);
      const c = await card();
      expect(within(c).getByRole('heading', { name: 'Getting started' })).toBeTruthy();
      expect(c.textContent).toContain('Dosh works like envelopes: every dollar you have goes into one, and you spend from the envelope.');
      expect(steps(c)).toEqual(['Add your accounts: next', 'Set up your pay: later', 'Make your envelopes: later', 'Give every dollar a job: later', 'Spend from the envelopes: later']);
      expect(c.querySelector('[aria-current="step"]')?.textContent).toContain('Your bank accounts and cards, with today’s balances.');
      expect(within(c).getByText('0 of 5 done')).toBeTruthy();
      // Later steps are one line: no sentence and no button.
      expect(within(c).queryByRole('button', { name: 'Set up pay' })).toBeNull();
      expect(screen.queryByText('No categories yet.')).toBeNull();
      // Between the headline and the table.
      const headline = screen.getByRole('region', { name: 'Month and view' });
      expect(headline.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      cleanup();
    }
  });

  it('ticks the steps the server says are done and opens the first one that is not', async () => {
    const fresh = await must(holder.api).createBudget('One step in');
    const b = must(holder.api).forBudget(fresh.id);
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    open(fresh.id);
    const c = await card();
    await waitFor(() => expect(steps(c)).toEqual(['Add your accounts: done', 'Set up your pay: next', 'Make your envelopes: later', 'Give every dollar a job: later', 'Spend from the envelopes: later']));
    expect(within(c.querySelector('li.done') as HTMLElement).getByText('Done')).toBeTruthy();
    expect(within(c).getByText('1 of 5 done')).toBeTruthy();
    expect(within(c).getByRole('button', { name: 'Set up pay' }).getAttribute('aria-haspopup')).toBe('dialog');
  });

  it('opens the add account dialog from step 1', async () => {
    const fresh = await must(holder.api).createBudget('No accounts');
    open(fresh.id);
    const add = await within(await card()).findByRole('button', { name: 'Add an account' });
    fireEvent.click(add);
    expect(addAccount).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(add);
  });

  it('adds the suggested list from step 3, says what was added from the answer, and stops offering it', async () => {
    const fresh = await must(holder.api).createBudget('Starter');
    const b = must(holder.api).forBudget(fresh.id);
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01',
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
      isActive: true, mode: null });
    open(fresh.id);
    const c = await card();
    expect(within(c).getByRole('button', { name: 'Add my own' }).getAttribute('aria-haspopup')).toBe('dialog');
    fireEvent.click(await within(c).findByRole('button', { name: 'Use a suggested list' }));
    expect(await screen.findByText('Added 13 categories in 3 groups. Rename or delete any in Categories.')).toBeTruthy();
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(await within(table).findByText('Christmas and gifts')).toBeTruthy();
    await waitFor(() => expect(steps(c)[2]).toBe('Make your envelopes: done'));
    expect(within(c).queryByRole('button', { name: 'Use a suggested list' })).toBeNull();
  });

  it('shows the server’s words when the suggested list is refused', async () => {
    const fresh = await must(holder.api).createBudget('Refused');
    const b = must(holder.api).forBudget(fresh.id);
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01',
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
      isActive: true, mode: null });
    open(fresh.id);
    const use = await within(await card()).findByRole('button', { name: 'Use a suggested list' });
    // Someone else adds a category meanwhile.
    const g = await b.createCategoryGroup({ name: 'Mine' });
    await b.createCategory({ groupId: g.id, name: 'Petrol' });
    fireEvent.click(use);
    expect(await screen.findByText('This budget already has categories, so the suggested list was not added. Add more in Categories.')).toBeTruthy();
  });

  it('says what still needs a job from the server’s figure, and has no button there', async () => {
    open(FIXTURE_BUDGET_ID);
    const c = await card();
    // The household has accounts, a pay, categories and spending; 342.00 is still unallocated.
    expect(steps(c)).toEqual(['Add your accounts: done', 'Set up your pay: done', 'Make your envelopes: done', 'Give every dollar a job: next', 'Spend from the envelopes: done']);
    const next = c.querySelector('[aria-current="step"]') as HTMLElement;
    expect(next.querySelector('p b')?.textContent).toBe('$342.00');
    expect(next.textContent).toContain('$342.00 still needs a job.');
    expect(within(next).queryAllByRole('button')).toEqual([]);
    expect(within(c).getByText('4 of 5 done')).toBeTruthy();
  });

  it('goes once all five are done and stays gone when a later change undoes one', async () => {
    const b = must(holder.api).forBudget(FIXTURE_BUDGET_ID);
    const before = (await b.getBudget('2026-12', 'month', 'now')).groups.flatMap((g) => g.categories).find((x) => x.id === 'groceries');
    const allocated = must(before).figures.allocatedCents;
    open(FIXTURE_BUDGET_ID);
    await card();
    await act(async () => { await b.setAllocation('2026-12', 'groceries', allocated + 34_200, 'month', 'now'); });
    cleanup();
    open(FIXTURE_BUDGET_ID);
    await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(localStorage.getItem(gettingStartedKey(FIXTURE_BUDGET_ID))).toBe('done'));
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
    // Money unallocated again does not bring it back.
    await act(async () => { await b.setAllocation('2026-12', 'groceries', allocated, 'month', 'now'); });
    cleanup();
    open(FIXTURE_BUDGET_ID);
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
  });

  it('goes when Hide is pressed, is remembered for that budget, and moves the focus on', async () => {
    open(FIXTURE_BUDGET_ID);
    const hide = within(await card()).getByRole('button', { name: 'Hide' });
    hide.focus();
    fireEvent.click(hide);
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull());
    expect(localStorage.getItem(gettingStartedKey(FIXTURE_BUDGET_ID))).toBe('hidden');
    await waitFor(() => expect(document.activeElement).not.toBe(document.body));
    cleanup();
    open(FIXTURE_BUDGET_ID);
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
  });

  it('ignores a stored value it does not know', async () => {
    localStorage.setItem(gettingStartedKey(FIXTURE_BUDGET_ID), 'gone for good');
    open(FIXTURE_BUDGET_ID);
    expect(await card()).toBeTruthy();
  });

  it('opens the first open cash account’s register from step 5', async () => {
    const fresh = await must(holder.api).createBudget('Spend next');
    const b = must(holder.api).forBudget(fresh.id);
    await b.createAccount({ name: 'Visa', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
    const cash = await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01',
      schedule: { pattern: 'monthlyOnDay', anchor: null, everyN: 1, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' },
      isActive: true, mode: null });
    await b.addStarterCategories();
    const groceries = (await b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Groceries');
    await b.setAllocation('2026-12', must(groceries).id, 100, 'month', 'now');
    open(fresh.id);
    const c = await card();
    await waitFor(() => expect(steps(c)[4]).toBe('Spend from the envelopes: next'));
    const link = within(c).getByRole('link', { name: 'Open an account' });
    expect(link.getAttribute('href')).toBe(`/b/${fresh.id}/accounts/${cash.id}`);
  });
});
