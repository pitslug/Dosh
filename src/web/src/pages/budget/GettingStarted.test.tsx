import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { BudgetMonth } from '../../api/types';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { BudgetScope } from '../../budgets/scope';
import { budgetViewKey, gettingStartedKey } from '../../budgets/paths';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';
import { AddAccount } from '../../shell/editAccount';
import { BudgetWindows } from '../../windows/BudgetWindows';

// A fixture server of this file's own, since its tests delete budgets, make them and write to them.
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

/**
 * The person's first budget (SPEC 4.38): every budget they can see is deleted first, since the card shows only on a new budget
 * when no budget they can see was created before it.
 */
async function firstBudget(name: string): Promise<{ id: string; b: BudgetApi }> {
  const server = must(holder.api);
  for (const old of await server.listBudgets()) await server.deleteBudget(old.id, { confirmName: old.name, currentPassword: 'right' });
  const made = await server.createBudget(name);
  return { id: made.id, b: server.forBudget(made.id) };
}

const MONTHLY = { pattern: 'monthlyOnDay' as const, anchor: null, everyN: 1, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };

/** A first budget with an account and a pay: step 3 is open. */
async function atEnvelopes(name: string) {
  const made = await firstBudget(name);
  await made.b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
  await made.b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
  return made;
}

/** A first budget at step 4: account, pay, the suggested list, a spend, and $500.00 unallocated. */
async function atStepFour(name: string) {
  const made = await atEnvelopes(name);
  await made.b.addStarterCategories();
  const groceries = must((await made.b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Groceries'));
  const account = must((await made.b.listAccounts()).find((a) => a.name === 'Everyday'));
  await made.b.createTransaction({ accountId: account.id, date: '2026-12-05', amountCents: -1_000, payeeName: 'Corner shop', categoryId: groceries.id });
  // Money with no job: the fixtures' Unallocated moves only with allocations, so a negative one stands for money come in.
  await made.b.setAllocation('2026-12', groceries.id, -50_000, 'month', 'now');
  return { ...made, groceries: groceries.id };
}

function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetPage /></BudgetScope.Provider>;
}

const addAccount = vi.fn();

function open(budgetId: string, layout: 'list' | 'runway' | 'board' = 'list', windows = false): QueryClient {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
  localStorage.setItem(budgetViewKey(budgetId), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  const page = (
    <MemoryRouter initialEntries={[`/b/${budgetId}/budget`]}>
      <Routes>
        <Route path="/b/:budgetId/budget" element={<InBudget />} />
        <Route path="/b/:budgetId/accounts/*" element={<p>Register page</p>} />
      </Routes>
    </MemoryRouter>
  );
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider><UndoProvider><AddAccount.Provider value={addAccount}>
        {windows ? <BudgetWindowsFor budgetId={budgetId}>{page}</BudgetWindowsFor> : page}
      </AddAccount.Provider></UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
  return qc;
}

/** The windows over the page, as the budget's frame mounts them, for the budget named. */
function BudgetWindowsFor({ budgetId, children }: { budgetId: string; children: React.ReactNode }) {
  return <BudgetScope.Provider value={budgetId}><BudgetWindows budget={{ id: budgetId, name: 'First', weekCountWeekday: 'friday', createdAt: '2026-12-10T00:00:00Z' }}>{children}</BudgetWindows></BudgetScope.Provider>;
}

const card = () => screen.findByRole('region', { name: 'Getting started' });
/** Each step's title, with whether it is done, open or later. */
const steps = (c: HTMLElement) => [...c.querySelectorAll('li.gs-step')].map((li) =>
  `${li.querySelector('b')?.textContent}: ${li.classList.contains('done') ? 'done' : li.classList.contains('next') ? 'next' : 'later'}`);

afterEach(() => { cleanup(); localStorage.clear(); addAccount.mockReset(); vi.restoreAllMocks(); });

describe('Getting started', () => {
  it('shows no card where the server sends none: an existing budget, or a second new one', async () => {
    // The household, made before the cut-over (the first test here, so it has not been deleted yet).
    open(FIXTURE_BUDGET_ID);
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
    cleanup();

    const { id } = await firstBudget('First');
    const second = await must(holder.api).createBudget('Second');
    open(second.id);
    await screen.findByText('No categories yet.');
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
    cleanup();
    open(id);
    expect(await card()).toBeTruthy();
  });

  it('shows on a person’s first new budget above the table, with nothing done and the first step open, in place of the empty note', async () => {
    const { id } = await firstBudget('New to envelopes');
    for (const layout of ['list', 'runway', 'board'] as const) {
      open(id, layout);
      const c = await card();
      expect(within(c).getByRole('heading', { name: 'Getting started' })).toBeTruthy();
      expect(c.textContent).toContain('Dosh works like envelopes: every dollar you have goes into one, and you spend from the envelope.');
      expect(steps(c)).toEqual(['Add your accounts: next', 'Set up your pay: later', 'Make your envelopes: later', 'Give every dollar a job: later', 'Spend from the envelopes: later']);
      expect(c.querySelector('[aria-current="step"]')?.textContent).toContain('Your bank accounts and cards, with today’s balances.');
      expect(within(c).getByText('0 of 5 done')).toBeTruthy();
      expect(within(c).queryByRole('button', { name: 'Set up pay' })).toBeNull();
      expect(screen.queryByText('No categories yet.')).toBeNull();
      const headline = screen.getByRole('region', { name: 'Month and view' });
      expect(headline.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      cleanup();
    }
  });

  it('ticks the steps the server says are done and opens the first one that is not', async () => {
    const { id, b } = await firstBudget('One step in');
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)).toEqual(['Add your accounts: done', 'Set up your pay: next', 'Make your envelopes: later', 'Give every dollar a job: later', 'Spend from the envelopes: later']));
    expect(within(c.querySelector('li.done') as HTMLElement).getByText('Done')).toBeTruthy();
    expect(within(c).getByText('1 of 5 done')).toBeTruthy();
    expect(within(c).getByRole('button', { name: 'Set up pay' }).getAttribute('aria-haspopup')).toBe('dialog');
  });

  it('opens the add account dialog from step 1', async () => {
    const { id } = await firstBudget('No accounts');
    open(id);
    const add = await within(await card()).findByRole('button', { name: 'Add an account' });
    fireEvent.click(add);
    expect(addAccount).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(add);
  });

  it('puts the focus on the next step’s button when a window opened from a step closes with that step done', async () => {
    const { id, b } = await firstBudget('Pay next');
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const qc = open(id, 'list', true);
    const c = await card();
    const setUp = await within(c).findByRole('button', { name: 'Set up pay' });
    setUp.focus();
    fireEvent.click(setUp);
    const win = await screen.findByRole('dialog', { name: 'Income' });
    // The pay is set up while the window is open, and the page's read lands with step 2 done, its button gone.
    await act(async () => {
      await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
      await qc.invalidateQueries();
    });
    await waitFor(() => expect(steps(c)[1]).toBe('Set up your pay: done'));
    expect(setUp.isConnected).toBe(false);
    fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(document.activeElement).toBe(within(c).getByRole('button', { name: 'Use a suggested list' })));
  });

  it('moves the focus on from a step’s button that goes while it has the focus, as when a window was closed before the refresh landed', async () => {
    const { id, b } = await firstBudget('Closed early');
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const qc = open(id, 'list', true);
    const c = await card();
    const setUp = await within(c).findByRole('button', { name: 'Set up pay' });
    setUp.focus();
    fireEvent.click(setUp);
    const win = await screen.findByRole('dialog', { name: 'Income' });
    await act(async () => { await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null }); });
    fireEvent.click(within(win).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(document.activeElement).toBe(setUp));
    // Only now does the page read again, and the button with the focus goes.
    await act(async () => { await qc.invalidateQueries(); });
    await waitFor(() => expect(steps(c)[1]).toBe('Set up your pay: done'));
    await waitFor(() => expect(document.activeElement).toBe(within(c).getByRole('button', { name: 'Use a suggested list' })));
  });

  // The card forgets its control once the focus has gone anywhere real outside it, even by way of nothing (a click on plain
  // text first): a later removal of that other place leaves the focus where the page put it (review, 19 December 2026).
  it('does not take the focus back once it went elsewhere, even after first going to nothing', async () => {
    const { id, b } = await firstBudget('Went elsewhere');
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const qc = open(id);
    const c = await card();
    const setUp = await within(c).findByRole('button', { name: 'Set up pay' });
    setUp.focus();
    act(() => setUp.blur());
    const elsewhere = document.createElement('button');
    document.body.append(elsewhere);
    act(() => elsewhere.focus());
    act(() => elsewhere.remove());
    expect(document.activeElement).toBe(document.body);

    await act(async () => {
      await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
      await qc.invalidateQueries();
    });
    await waitFor(() => expect(steps(c)[1]).toBe('Set up your pay: done'));
    expect(setUp.isConnected).toBe(false);
    expect(document.activeElement).toBe(document.body);
  });

  // A window or dialog over the page owns the focus: the card never pulls it behind one (review, 19 December 2026).
  it('does not take the focus while a window or dialog is open over the page', async () => {
    const { id, b } = await firstBudget('Window open');
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    const qc = open(id);
    const c = await card();
    const setUp = await within(c).findByRole('button', { name: 'Set up pay' });
    setUp.focus();
    act(() => setUp.blur());
    for (const over of ['<div class="win" role="dialog" aria-label="Income"></div>', '<div class="dialog" role="dialog" aria-modal="true" aria-label="Add an account"></div>']) {
      const holder = document.createElement('div');
      holder.innerHTML = over;
      document.body.append(holder);
      try {
        const step = steps(c).findIndex((x) => x.endsWith(': next'));
        await act(async () => {
          if (step === 1) await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
          else await b.addStarterCategories();
          await qc.invalidateQueries();
        });
        await waitFor(() => expect(steps(c)[step]).toMatch(/: done$/));
        expect(document.activeElement).toBe(document.body);
      } finally { holder.remove(); }
      // The next step's button takes the focus and lets it go to nothing, as the first did.
      const next = must(c.querySelector<HTMLElement>('[data-focus-home]'));
      next.focus();
      act(() => next.blur());
    }
  });

  it('adds the suggested list from step 3, says what was added from the answer, stops offering it and puts the focus on the card', async () => {
    const { id } = await atEnvelopes('Starter');
    open(id);
    const c = await card();
    expect(within(c).getByRole('button', { name: 'Add my own' }).getAttribute('aria-haspopup')).toBe('dialog');
    const use = await within(c).findByRole('button', { name: 'Use a suggested list' });
    use.focus();
    fireEvent.click(use);
    expect(await screen.findByText('Added 13 categories in 3 groups. Rename or delete any in Categories.')).toBeTruthy();
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(await within(table).findByText('Christmas and gifts')).toBeTruthy();
    await waitFor(() => expect(steps(c)[2]).toBe('Make your envelopes: done'));
    expect(within(c).queryByRole('button', { name: 'Use a suggested list' })).toBeNull();
    // Step 4 has no button, so the card's heading takes the focus its button had.
    await waitFor(() => expect(document.activeElement).toBe(within(c).getByRole('heading', { name: 'Getting started' })));
  });

  it('says so and sends nothing when the list is pressed again before the refresh after it lands', async () => {
    const { id, b } = await atEnvelopes('Pressed twice');
    open(id);
    const use = await within(await card()).findByRole('button', { name: 'Use a suggested list' });
    const add = vi.spyOn(b, 'addStarterCategories');
    // The refresh after the write is held.
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const read = b.getBudget.bind(b);
    vi.spyOn(b, 'getBudget').mockImplementation(async (...args): Promise<BudgetMonth> => { await held; return read(...args); });
    try {
      fireEvent.click(use);
      await screen.findByText('Added 13 categories in 3 groups. Rename or delete any in Categories.');
      fireEvent.click(use);
      expect(await screen.findByText('The suggested list is still being added.')).toBeTruthy();
      expect(add).toHaveBeenCalledTimes(1);
    } finally {
      release();
    }
  });

  it('shows the server’s words when the suggested list is refused', async () => {
    const { id, b } = await atEnvelopes('Refused');
    open(id);
    const use = await within(await card()).findByRole('button', { name: 'Use a suggested list' });
    const g = await b.createCategoryGroup({ name: 'Mine' });
    await b.createCategory({ groupId: g.id, name: 'Petrol' });
    fireEvent.click(use);
    expect(await screen.findByText('This budget already has categories, so the suggested list was not added. Add more in Categories.')).toBeTruthy();
  });

  it('says this month’s money still needs a job from the server’s figure, and has no button there', async () => {
    const { id } = await atStepFour('Step four');
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)).toEqual(['Add your accounts: done', 'Set up your pay: done', 'Make your envelopes: done', 'Give every dollar a job: next', 'Spend from the envelopes: done']));
    const next = c.querySelector('[aria-current="step"]') as HTMLElement;
    expect(next.textContent).toContain('Move this month’s money from Unallocated into your categories until it is $0.');
    expect(next.querySelector('p b')?.textContent).toBe('$500.00');
    expect(next.textContent).toContain('$500.00 still needs a job.');
    expect(within(next).queryAllByRole('button')).toEqual([]);
    expect(within(c).getByText('4 of 5 done')).toBeTruthy();
  });

  it('goes once all five are done and stays gone when a later change undoes one', async () => {
    const { id, b, groceries } = await atStepFour('All done');
    open(id);
    await card();
    await act(async () => { await b.setAllocation('2026-12', groceries, 100, 'month', 'now'); });
    cleanup();
    open(id);
    await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(localStorage.getItem(gettingStartedKey(id))).toBe('done'));
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
    await act(async () => { await b.setAllocation('2026-12', groceries, -50_000, 'month', 'now'); });
    cleanup();
    open(id);
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
  });

  it('goes when Skip is pressed, is remembered for that budget, and puts the focus on the first control after it that takes one', async () => {
    const { id } = await atStepFour('Skipped');
    open(id);
    const c = await card();
    // A control right after the card that cannot take the focus is passed over.
    const blocker = document.createElement('button');
    blocker.disabled = true;
    blocker.textContent = 'Not this one';
    c.after(blocker);
    const skip = within(c).getByRole('button', { name: 'Skip' });
    skip.focus();
    fireEvent.click(skip);
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull());
    expect(localStorage.getItem(gettingStartedKey(id))).toBe('hidden');
    await waitFor(() => expect(document.activeElement).not.toBe(document.body));
    const focused = document.activeElement as HTMLElement;
    expect(focused).not.toBe(blocker);
    expect((focused as HTMLButtonElement).disabled ?? false).toBe(false);
    expect(focused.tabIndex).toBeGreaterThanOrEqual(0);
    expect(blocker.compareDocumentPosition(focused) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    blocker.remove();
    cleanup();
    open(id);
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
  });

  it('ignores a stored value it does not know', async () => {
    const { id } = await firstBudget('Stored nonsense');
    localStorage.setItem(gettingStartedKey(id), 'gone for good');
    open(id);
    expect(await card()).toBeTruthy();
  });

  it('opens the first open cash account’s register from step 5', async () => {
    const { id, b } = await firstBudget('Spend next');
    await b.createAccount({ name: 'Visa', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
    const cash = await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
    await b.addStarterCategories();
    const groceries = (await b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Groceries');
    await b.setAllocation('2026-12', must(groceries).id, 100, 'month', 'now');
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)[4]).toBe('Spend from the envelopes: next'));
    const link = within(c).getByRole('link', { name: 'Open an account' });
    expect(link.getAttribute('href')).toBe(`/b/${id}/accounts/${cash.id}`);
  });
});
