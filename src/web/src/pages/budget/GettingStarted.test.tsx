import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { BudgetMonth, NeedWrite } from '../../api/types';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { BudgetScope } from '../../budgets/scope';
import { budgetViewKey, gettingStartedKey } from '../../budgets/paths';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';
import { AddAccount } from '../../shell/editAccount';
import { BudgetWindows } from '../../windows/BudgetWindows';
import { BudgetMenu } from '../../shell/BudgetMenu';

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

/** A new budget with nothing in it. */
async function newBudget(name: string): Promise<{ id: string; b: BudgetApi }> {
  const server = must(holder.api);
  const made = await server.createBudget(name);
  return { id: made.id, b: server.forBudget(made.id) };
}

const MONTHLY = { pattern: 'monthlyOnDay' as const, anchor: null, everyN: 1, dayOfMonth: 15, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };

/** What Groceries needs, $200 a week. */
const WEEKLY: NeedWrite = { kind: 'weekly', amountCents: 20_000 };

/** A new budget with an account and a pay: step 3 is open. */
async function atEnvelopes(name: string) {
  const made = await newBudget(name);
  await made.b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
  await made.b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
  return made;
}

/** A new budget at Give every dollar a job: account, pay, the suggested list, a need and a spend, with nothing allocated. */
async function atAllocate(name: string) {
  const made = await atEnvelopes(name);
  await made.b.addStarterCategories();
  const groceries = must((await made.b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Groceries'));
  await made.b.setNeed(groceries.id, WEEKLY);
  const account = must((await made.b.listAccounts()).find((a) => a.name === 'Everyday'));
  await made.b.createTransaction({ accountId: account.id, date: '2026-12-05', amountCents: -1_000, payeeName: 'Corner shop', categoryId: groceries.id });
  return { ...made, groceries: groceries.id };
}

function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetMenu /><BudgetPage /></BudgetScope.Provider>;
}
function OnRegister() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetMenu /><p>Register page</p></BudgetScope.Provider>;
}
/** The address, and what its history entry carries. */
function Where() {
  const { pathname, search, state } = useLocation();
  return <output data-testid="where">{pathname + search + ' ' + JSON.stringify(state)}</output>;
}

const addAccount = vi.fn();

function open(budgetId: string, layout: 'list' | 'runway' | 'board' = 'list', windows = false, at = 'budget'): QueryClient {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
  localStorage.setItem(budgetViewKey(budgetId), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  const page = (
    <MemoryRouter initialEntries={[`/b/${budgetId}/${at}`]}>
      <Where />
      <Routes>
        <Route path="/b/:budgetId/budget" element={<InBudget />} />
        <Route path="/b/:budgetId/accounts/*" element={<OnRegister />} />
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
  return <BudgetScope.Provider value={budgetId}><BudgetWindows budget={{ id: budgetId, name: 'First', weekCountWeekday: 'friday', createdAt: '2026-12-10T00:00:00Z', canEdit: true }}>{children}</BudgetWindows></BudgetScope.Provider>;
}

const card = () => screen.findByRole('region', { name: 'Getting started' });
/** Each step's title, with whether it is done, open or later. */
const steps = (c: HTMLElement) => [...c.querySelectorAll('li.gs-step')].map((li) =>
  `${li.querySelector('b')?.textContent}: ${li.classList.contains('done') ? 'done' : li.classList.contains('next') ? 'next' : 'later'}`);

afterEach(() => { cleanup(); localStorage.clear(); addAccount.mockReset(); vi.restoreAllMocks(); });

describe('Getting started', () => {
  it('suggests itself on any budget with a step still to do, an older or second one included, and not where all are done', async () => {
    open(FIXTURE_BUDGET_ID);
    await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(localStorage.getItem(gettingStartedKey(FIXTURE_BUDGET_ID))).toBe('done'));
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
    cleanup();

    const { id } = await newBudget('Beside the household');
    open(id);
    expect(steps(await card())[0]).toBe('Add your accounts: next');
  });

  it('shows on a new budget above the table, with nothing done and the first step open, in place of the empty note', async () => {
    const { id } = await newBudget('New to envelopes');
    for (const layout of ['list', 'runway', 'board'] as const) {
      open(id, layout);
      const c = await card();
      expect(within(c).getByRole('heading', { name: 'Getting started' })).toBeTruthy();
      expect(c.textContent).toContain('Dosh works like envelopes: every dollar you have goes into one, and you spend from the envelope.');
      expect(steps(c)).toEqual(['Add your accounts: next', 'Set up your pay: later', 'Make your envelopes: later', 'Say what each one needs: later', 'Give every dollar a job: later', 'Spend from the envelopes: later']);
      expect(c.querySelector('[aria-current="step"]')?.textContent).toContain('Your bank accounts and cards, with today’s balances.');
      expect(within(c).getByText('0 of 6 done')).toBeTruthy();
      expect(within(c).queryByRole('button', { name: 'Set up pay' })).toBeNull();
      expect(screen.queryByText('No categories yet.')).toBeNull();
      const headline = screen.getByRole('region', { name: 'Month and view' });
      expect(headline.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      cleanup();
    }
  });

  it('ticks the steps the server says are done and opens the first one that is not', async () => {
    const { id, b } = await newBudget('One step in');
    await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)).toEqual(['Add your accounts: done', 'Set up your pay: next', 'Make your envelopes: later', 'Say what each one needs: later', 'Give every dollar a job: later', 'Spend from the envelopes: later']));
    expect(within(c.querySelector('li.done') as HTMLElement).getByText('Done')).toBeTruthy();
    expect(within(c).getByText('1 of 6 done')).toBeTruthy();
    expect(within(c).getByRole('button', { name: 'Set up pay' }).getAttribute('aria-haspopup')).toBe('dialog');
  });

  it('opens the add account dialog from step 1', async () => {
    const { id } = await newBudget('No accounts');
    open(id);
    const add = await within(await card()).findByRole('button', { name: 'Add an account' });
    fireEvent.click(add);
    expect(addAccount).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(add);
  });

  it('puts the focus on the next step’s button when a window opened from a step closes with that step done', async () => {
    const { id, b } = await newBudget('Pay next');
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
    const { id, b } = await newBudget('Closed early');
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
    const { id, b } = await newBudget('Went elsewhere');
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
    const { id, b } = await newBudget('Window open');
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
    // The next step's button takes the focus its button had.
    await waitFor(() => expect(document.activeElement).toBe(within(c).getByRole('button', { name: 'Set Needs for Rent or mortgage' })));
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

  it('opens the need window for the first shown category without a need, and a saved one ticks the step and moves the focus on', async () => {
    const { id, b } = await atEnvelopes('Needs next');
    await b.createAccount({ name: 'Visa', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
    await b.addStarterCategories();
    // The first is hidden, and the second is a parent whose line items are all hidden: neither may be given a need from the page.
    const byName = async (name: string) => must((await b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === name));
    await b.updateCategory((await byName('Rent or mortgage')).id, { isHidden: true });
    const bills = must((await b.listCategories()).find((g) => g.name === 'Bills'));
    const solar = await b.createCategory({ groupId: bills.id, parentId: (await byName('Power')).id, name: 'Solar' });
    await b.updateCategory(solar.id, { isHidden: true });
    // The third is the monthly buffer, which takes no need.
    await b.updateCategory((await byName('Water')).id, { isMonthlyBuffer: true });
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)[3]).toBe('Say what each one needs: next'));
    const next = c.querySelector('[aria-current="step"]') as HTMLElement;
    expect(next.textContent).toContain('Groceries might need $200 a week, and rent $2,000 by the 1st.');
    const set = await within(next).findByRole('button', { name: 'Set Needs for Phone and internet' });
    expect(set.getAttribute('aria-haspopup')).toBe('dialog');
    fireEvent.click(set);
    // The window draws itself afresh once its read lands, so the box is waited for before the window is read.
    fireEvent.change(await screen.findByRole('combobox', { name: 'Needed' }), { target: { value: 'monthly' } });
    const dialog = screen.getByRole('dialog', { name: 'What Phone and internet needs' });
    fireEvent.change(within(dialog).getByLabelText('Amount'), { target: { value: '90' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(() => expect(steps(c)[3]).toBe('Say what each one needs: done'));
    expect(within(c).queryByRole('button', { name: /^Set Needs for/ })).toBeNull();
    // Give every dollar a job has no button, so the card's heading takes the focus.
    await waitFor(() => expect(document.activeElement).toBe(within(c).getByRole('heading', { name: 'Getting started' })));
  });

  it('offers a category whose need is switched off, as the read gives it none', async () => {
    const { id, b } = await atEnvelopes('Switched off');
    await b.addStarterCategories();
    const rent = must((await b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Rent or mortgage'));
    const item = await b.createScheduledItem({ kind: 'bill', name: 'Rent', amountCents: 200_000, categoryId: rent.id, startDate: '2026-12-15', schedule: MONTHLY, isActive: true, mode: 'topUp' });
    await b.updateScheduledItem(item.id, { isActive: false });
    open(id);
    const c = await card();
    expect(await within(c).findByRole('button', { name: 'Set Needs for Rent or mortgage' })).toBeTruthy();
  });

  it('never offers the nominated buffer, even one not in effect, and offers the Categories window when no category can take a need', async () => {
    const { id, b } = await atEnvelopes('Only a buffer');
    const g = await b.createCategoryGroup({ name: 'Mine' });
    const buffer = await b.createCategory({ groupId: g.id, name: 'Buffer' });
    await b.updateCategory(buffer.id, { isMonthlyBuffer: true });
    // Stored data the app does not write can leave the nomination out of effect, with no need on the read.
    const read = b.getBudget.bind(b);
    vi.spyOn(b, 'getBudget').mockImplementation(async (...args): Promise<BudgetMonth> => {
      const m = await read(...args);
      return { ...m, groups: m.groups.map((x) => ({ ...x, categories: x.categories.map((y) => (y.id === buffer.id ? { ...y, need: null } : y)) })) };
    });
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)[3]).toBe('Say what each one needs: next'));
    expect((await within(c).findByRole('button', { name: 'Add my own' })).getAttribute('aria-haspopup')).toBe('dialog');
    expect(within(c).queryByRole('button', { name: /^Set Needs for/ })).toBeNull();
  });

  it('puts the focus on the card when the need window closes after the step was done another way', async () => {
    const { id, b } = await atEnvelopes('Needs set elsewhere');
    await b.addStarterCategories();
    const qc = open(id);
    const c = await card();
    fireEvent.click(await within(c).findByRole('button', { name: 'Set Needs for Rent or mortgage' }));
    await screen.findByRole('combobox', { name: 'Needed' });
    const dialog = screen.getByRole('dialog', { name: 'What Rent or mortgage needs' });
    const groceries = must((await b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Groceries'));
    await act(async () => { await b.setNeed(groceries.id, WEEKLY); await qc.invalidateQueries(); });
    await waitFor(() => expect(steps(c)[3]).toBe('Say what each one needs: done'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(() => expect(document.activeElement).toBe(within(c).getByRole('heading', { name: 'Getting started' })));
  });

  it('says this month’s money still needs a job from the server’s figure, and has no button there', async () => {
    const { id, b } = await atAllocate('Step four');
    const read = b.getBudget.bind(b);
    // The fixtures' Unallocated moves only with allocations, so the server's figure is put on its answer here.
    vi.spyOn(b, 'getBudget').mockImplementation(async (...args): Promise<BudgetMonth> => {
      const m = await read(...args);
      return { ...m, gettingStarted: { ...m.gettingStarted, stillNeedsAJobCents: 50_000 } };
    });
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)).toEqual(['Add your accounts: done', 'Set up your pay: done', 'Make your envelopes: done', 'Say what each one needs: done', 'Give every dollar a job: next', 'Spend from the envelopes: done']));
    const next = c.querySelector('[aria-current="step"]') as HTMLElement;
    expect(next.textContent).toContain('Move this month’s money from Unallocated into your categories until it is $0.');
    expect(next.querySelector('p b')?.textContent).toBe('$500.00');
    expect(next.textContent).toContain('$500.00 still needs a job.');
    expect(within(next).queryAllByRole('button')).toEqual([]);
    expect(within(c).getByText('5 of 6 done')).toBeTruthy();
  });

  it('goes once money is first allocated with the rest done, and stays gone when that is undone', async () => {
    const { id, b, groceries } = await atAllocate('All done');
    open(id);
    await card();
    cleanup();
    await b.setAllocation('2026-12', groceries, 100, 'month', 'now');
    open(id);
    await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(localStorage.getItem(gettingStartedKey(id))).toBe('done'));
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
    cleanup();
    await b.setAllocation('2026-12', groceries, 0, 'month', 'now');
    open(id);
    await screen.findByRole('region', { name: 'Categories' });
    expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull();
  });

  it('goes when Skip is pressed, is remembered for that budget, and puts the focus on the first control after it that takes one', async () => {
    const { id } = await atAllocate('Skipped');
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
    const { id } = await newBudget('Stored nonsense');
    localStorage.setItem(gettingStartedKey(id), 'gone for good');
    open(id);
    expect(await card()).toBeTruthy();
  });

  it('opens the first open cash account’s register from the last step', async () => {
    const { id, b } = await newBudget('Spend next');
    await b.createAccount({ name: 'Visa', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
    const cash = await b.createAccount({ name: 'Everyday', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await b.createScheduledItem({ kind: 'pay', name: 'Wages', amountCents: 100, categoryId: null, startDate: '2026-12-01', schedule: MONTHLY, isActive: true, mode: null });
    await b.addStarterCategories();
    const groceries = (await b.listCategories()).flatMap((g) => g.categories).find((x) => x.name === 'Groceries');
    await b.setNeed(must(groceries).id, WEEKLY);
    await b.setAllocation('2026-12', must(groceries).id, 100, 'month', 'now');
    open(id);
    const c = await card();
    await waitFor(() => expect(steps(c)[5]).toBe('Spend from the envelopes: next'));
    const link = within(c).getByRole('link', { name: 'Open an account' });
    expect(link.getAttribute('href')).toBe(`/b/${id}/accounts/${cash.id}`);
  });
});

/** Getting started, from the budget menu. */
async function fromMenu() {
  fireEvent.click(await screen.findByRole('button', { name: /budget menu$/ }));
  fireEvent.click(await screen.findByRole('link', { name: 'Getting started' }));
}
const heading = (c: HTMLElement) => within(c).getByRole('heading', { name: 'Getting started' });

describe('Getting started, brought back from the budget menu', () => {
  it('shows every step with its sentence on a budget with all of them done, the focus on its heading, until Close', async () => {
    open(FIXTURE_BUDGET_ID);
    await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(localStorage.getItem(gettingStartedKey(FIXTURE_BUDGET_ID))).toBe('done'));
    await fromMenu();
    const c = await card();
    await waitFor(() => expect(document.activeElement).toBe(heading(c)));
    expect(steps(c).every((x) => x.endsWith(': done'))).toBe(true);
    expect([...c.querySelectorAll('li.gs-step p')]).toHaveLength(6);
    expect(c.textContent).toContain('When you are paid and roughly how much');
    // Done, so nothing is said to be left, whatever Unallocated holds, and no step offers its button.
    expect(c.textContent).not.toContain('still needs a job');
    expect(c.querySelectorAll('.gs-act')).toHaveLength(0);
    expect(within(c).getByText('6 of 6 done')).toBeTruthy();
    expect(within(c).queryByRole('button', { name: 'Skip' })).toBeNull();
    // Taken once: the history entry no longer asks, so a reload or Back does not bring it back.
    expect(screen.getByTestId('where').textContent).toBe(`/b/${FIXTURE_BUDGET_ID}/budget null`);

    fireEvent.click(within(c).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull());
    expect(localStorage.getItem(gettingStartedKey(FIXTURE_BUDGET_ID))).toBe('done');
    // And again, any time.
    await fromMenu();
    expect(await card()).toBeTruthy();
  });

  it('comes back after Skip with the next step’s button, and Close leaves it skipped', async () => {
    const { id } = await newBudget('Skipped, then wanted');
    localStorage.setItem(gettingStartedKey(id), 'hidden');
    open(id);
    await screen.findByText('No categories yet.');
    await fromMenu();
    const c = await card();
    expect(within(c).getByRole('button', { name: 'Add an account' })).toBeTruthy();
    expect([...c.querySelectorAll('li.gs-step p')]).toHaveLength(6);
    fireEvent.click(within(c).getByRole('button', { name: 'Close' }));
    expect(await screen.findByText('No categories yet.')).toBeTruthy();
    expect(localStorage.getItem(gettingStartedKey(id))).toBe('hidden');
  });

  it('asked for with steps left, is still there after following a step to another page and coming back', async () => {
    const { id } = await newBudget('Skipped, then followed');
    localStorage.setItem(gettingStartedKey(id), 'hidden');
    open(id);
    await screen.findByText('No categories yet.');
    await fromMenu();
    await card();
    cleanup();
    open(id);
    expect(within(await card()).getByRole('button', { name: 'Skip' })).toBeTruthy();
  });

  it('leaves the focus in a window opened before the page’s read brought the card', async () => {
    const { id, b } = await newBudget('Slow read');
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const read = b.getBudget.bind(b);
    vi.spyOn(b, 'getBudget').mockImplementation(async (...args): Promise<BudgetMonth> => { const m = await read(...args); await held; return m; });
    const over = document.createElement('div');
    over.innerHTML = '<div class="win" role="dialog" aria-label="Categories"><input aria-label="Name" /></div>';
    try {
      open(id);
      await fromMenu();
      document.body.append(over);
      const input = must(over.querySelector('input'));
      input.focus();
      release();
      await card();
      expect(document.activeElement).toBe(input);
    } finally { release(); over.remove(); }
  });

  it('stays until Close when the last step is done while it is brought back', async () => {
    const { id, b, groceries } = await atAllocate('Finished while open');
    const qc = open(id);
    await card();
    await fromMenu();
    await act(async () => { await b.setAllocation('2026-12', groceries, 100, 'month', 'now'); await qc.invalidateQueries(); });
    const c = await card();
    await waitFor(() => expect(within(c).getByText('6 of 6 done')).toBeTruthy());
    expect(localStorage.getItem(gettingStartedKey(id))).toBe('done');
    fireEvent.click(within(c).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull());
  });

  it('moves the focus to a card already showing each time it is asked for, and Close puts it away for good', async () => {
    const { id } = await newBudget('Already showing');
    open(id);
    const c = await card();
    for (let i = 0; i < 2; i++) {
      await fromMenu();
      await waitFor(() => expect(document.activeElement).toBe(heading(c)));
    }
    fireEvent.click(within(c).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Getting started' })).toBeNull());
    expect(localStorage.getItem(gettingStartedKey(id))).toBe('hidden');
  });

  it('opens on the budget page from another page, and keeps the month on screen from the budget page', async () => {
    open(FIXTURE_BUDGET_ID, 'list', false, 'accounts/all');
    await screen.findByText('Register page');
    await fromMenu();
    const c = await card();
    await waitFor(() => expect(document.activeElement).toBe(heading(c)));
    expect(screen.getByTestId('where').textContent).toBe(`/b/${FIXTURE_BUDGET_ID}/budget null`);
    cleanup();

    open(FIXTURE_BUDGET_ID, 'list', false, 'budget?month=2027-01');
    await screen.findByRole('region', { name: 'Categories' });
    await fromMenu();
    await card();
    await waitFor(() => expect(screen.getByTestId('where').textContent).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2027-01 null`));
  });
});
