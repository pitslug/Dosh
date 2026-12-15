import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The headline's Fund (owner, 3 December 2026; SPEC 4.6): the whole app against the invented server, fresh for each test.
// The invented December starts with $342.00 unallocated against $361.67 underfunded; Holiday has $1,540.00 spare and
// Christmas and gifts $385.20 (SPEC 2.2, "Spare").
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);

function open() {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ mode: 'now', layout: 'list' }));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}

/** Leaves the month with exactly this much unallocated, by allocating to the card's payment category (it has no need). */
async function setUnallocated(cents: number) {
  const b = await home().getBudget('2026-12', 'month', 'now');
  await home().setAllocation('2026-12', 'cardpay', b.unallocatedCents - cents, 'month', 'now');
}

const headline = () => screen.findByRole('region', { name: 'Headline figures' });
// Undo, Redo, the layouts and the modes sit in the header's second row (SPEC 4.30).
const bar = () => screen.findByRole('region', { name: 'Month and view' });
const toastText = () => document.getElementById('toast')?.textContent ?? '';
const fundButton = async () => within(await headline()).findByRole('button', { name: 'Fund it' });
const spyFund = () => vi.spyOn(home(), 'fundUnderfunded');
const optionTexts = (d: HTMLElement) => within(d).getAllByRole('option').map((o) => o.textContent);
const HOLIDAY = 'From Later: Holiday: $1,540.00 spare';
const GIFTS = 'From Later: Christmas and gifts: $385.20 spare';
const ALL = 'All of it: takes Unallocated below zero';
const selected = (d: HTMLElement) => within(d).getAllByRole('option').filter((o) => o.getAttribute('aria-selected') === 'true').map((o) => o.textContent);

async function openBox() {
  fireEvent.click(await fundButton());
  return screen.findByRole('dialog', { name: /^Fund / });
}

describe('the headline Fund', () => {
  it('is a button labelled Fund it even with nothing unallocated', async () => {
    await setUnallocated(-5_000);
    open();
    const button = await fundButton();
    expect(button.classList.contains('linkbtn')).toBe(true);
    expect(screen.queryByText('Nothing unallocated to fund it from')).toBeNull();
  });

  it('funds at once, with no box, when Unallocated covers it all', async () => {
    // The server says Unallocated covers it all; the request is held unanswered.
    const budget = home();
    const real = budget.getBudget.bind(budget);
    vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => ({ ...(await real(...args)), fund: { underfundedCents: 36_167, fromUnallocatedCents: 36_167, untilPay: null } }));
    const fund = spyFund().mockImplementation(() => new Promise(() => undefined));
    open();
    fireEvent.click(await fundButton());
    await waitFor(() => expect(fund).toHaveBeenCalledTimes(1));
    expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', false);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('otherwise asks, headed by the total, with From Unallocated chosen, each category with spare money, and All of it last', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    expect(within(d).getByRole('heading').textContent).toBe('Fund $361.67 underfunded');
    expect(optionTexts(d)).toEqual(['From Unallocated: funds $342.00', HOLIDAY, GIFTS, ALL]);
    expect(selected(d)).toEqual(['From Unallocated: funds $342.00']);
    expect(document.activeElement).toBe(within(d).getByRole('listbox'));
    expect(fund).not.toHaveBeenCalled();
  });

  it('takes From Unallocated on Enter, never below zero, and puts the focus back on Fund it', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'Enter' });
    await waitFor(() => expect(fund).toHaveBeenCalledTimes(1));
    expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', false);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(await fundButton());
  });

  it('sends belowZero only after the person arrows to All of it', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    const list = within(d).getByRole('listbox');
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual([GIFTS]);
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual([ALL]);
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual([ALL]);
    fireEvent.keyDown(list, { key: 'Enter' });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', true));
    expect(fund).toHaveBeenCalledTimes(1);
  });

  it('scrolls the list to the choice the arrow keys land on, so what Enter will send is always in sight', async () => {
    const seen: string[] = [];
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = function scrollIntoView(this: Element) { seen.push(this.textContent ?? ''); };
    try {
      spyFund();
      open();
      const d = await openBox();
      fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'ArrowDown' });
      fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'ArrowDown' });
      await waitFor(() => expect(seen[seen.length - 1]).toBe(GIFTS));
    } finally {
      Element.prototype.scrollIntoView = original;
    }
  });

  it('sends belowZero when the person points to All of it and presses Fund', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    fireEvent.click(within(d).getByRole('option', { name: 'All of it: takes Unallocated below zero' }));
    expect(fund).not.toHaveBeenCalled();
    fireEvent.click(within(d).getByRole('button', { name: 'Fund' }), { detail: 1 });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', true));
  });

  it('with nothing unallocated offers no From Unallocated, chooses nothing, and Enter and Fund wait for a choice', async () => {
    await setUnallocated(-5_000);
    const fund = spyFund();
    open();
    const d = await openBox();
    expect(optionTexts(d)).toEqual([HOLIDAY, GIFTS, ALL]);
    expect(selected(d)).toEqual([]);
    const list = within(d).getByRole('listbox');
    fireEvent.keyDown(list, { key: 'Enter' });
    fireEvent.click(within(d).getByRole('button', { name: 'Fund' }), { detail: 1 });
    expect(fund).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBe(d);
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual([HOLIDAY]);
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual([ALL]);
    fireEvent.keyDown(list, { key: 'Enter' });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', true));
  });

  it('sends fromCategoryId for a category chosen by arrow, and names it in the toast and the undo label', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    const list = within(d).getByRole('listbox');
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual([HOLIDAY]);
    fireEvent.keyDown(list, { key: 'Enter' });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', false, 'holiday'));
    expect(fund).toHaveBeenCalledTimes(1);
    expect(await screen.findByText(/^Allocated \$361\.67 across \d+ categories from Holiday\.$/)).toBeTruthy();
    const second = within(await bar());
    await waitFor(() => expect(second.getByRole('button', { name: 'Undo' }).getAttribute('title')).toContain('from Holiday in December'));
  });

  it('says the source is itself short when the server funded nothing and reports the source short', async () => {
    // The fixtures do not send sourceUnderfundedCents yet: the answer is the server's shape, with the month read back.
    const budget = home();
    spyFund().mockImplementation(async (month) => ({
      undoStepId: null, allocatedCents: 0, funded: [], leftShort: [], sourceUnderfundedCents: 12_345,
      month: await budget.getBudget(month, 'month', 'now'),
    }));
    open();
    const d = await openBox();
    fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'ArrowDown' });
    fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'Enter' });
    await waitFor(() => expect(toastText()).toBe('Holiday is short by $123.45 itself, so it has nothing spare.'));
  });

  it('sends fromCategoryId for a category pointed to when Fund is pressed', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    fireEvent.click(within(d).getByRole('option', { name: GIFTS }));
    fireEvent.click(within(d).getByRole('button', { name: 'Fund' }), { detail: 1 });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', false, 'gifts'));
  });

  it('a held Enter on a category chosen sends nothing, and Escape closes the box', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    const list = within(d).getByRole('listbox');
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(fireEvent.keyDown(list, { key: 'Enter', repeat: true })).toBe(false);
    expect(fund).not.toHaveBeenCalled();
    expect(fireEvent.keyDown(list, { key: 'Escape' })).toBe(false);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(fund).not.toHaveBeenCalled();
  });

  it('does nothing on a held Enter, in the box or on Fund it', async () => {
    const fund = spyFund();
    open();
    const button = await fundButton();
    expect(fireEvent.keyDown(button, { key: 'Enter', repeat: true })).toBe(false);
    const d = await openBox();
    expect(fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'Enter', repeat: true })).toBe(false);
    expect(fund).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBe(d);
  });

  it('ignores the second click of a double click on Fund, and sends one request', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    const confirm = within(d).getByRole('button', { name: 'Fund' });
    fireEvent.click(confirm, { detail: 2 });
    expect(fund).not.toHaveBeenCalled();
    act(() => {
      fireEvent.click(confirm, { detail: 1 });
      fireEvent.click(confirm, { detail: 1 });
    });
    await waitFor(() => expect(fund).toHaveBeenCalledTimes(1));
    expect(fund).toHaveBeenCalledWith('2026-12', undefined, 'month', 'now', false);
  });

  it('ignores the second click of a double click on Fund it, so the box it opened stays open', async () => {
    open();
    const d = await openBox();
    fireEvent.click(await fundButton(), { detail: 2 });
    expect(screen.getByRole('dialog')).toBe(d);
  });

  it('after a press that funds everything, puts the focus on the Underfunded fact rather than dropping it to the page', async () => {
    await setUnallocated(100_000);
    open();
    const button = await fundButton();
    button.focus();
    fireEvent.click(button);
    const fact = await within(await headline()).findByText('every need is met');
    await waitFor(() => expect(document.activeElement).toBe(fact.closest('.fact')));
    expect(document.activeElement).not.toBe(document.body);
  });

  it('takes no focus later when the refresh after a run still shows something underfunded', async () => {
    // The run's answer says everything was funded, but the refresh that lands after it (another change meanwhile) still
    // shows $5.00 underfunded. Later still, an unrelated refresh shows nothing underfunded while the focus is on the page.
    await setUnallocated(100_000);
    const budget = home();
    const realFund = budget.fundUnderfunded.bind(budget);
    const realRead = budget.getBudget.bind(budget);
    let stillShort = false;
    vi.spyOn(budget, 'fundUnderfunded').mockImplementation(async (...args) => { const r = await realFund(...args); stillShort = true; return r; });
    vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => {
      const b = await realRead(...args);
      return stillShort ? { ...b, fund: { underfundedCents: 500, fromUnallocatedCents: 500, untilPay: null } } : b;
    });
    const qc = open();
    const button = await fundButton();
    button.focus();
    fireEvent.click(button);
    await waitFor(() => expect(budget.fundUnderfunded).toHaveBeenCalledTimes(1));
    await waitFor(async () => expect((await fundButton()).getAttribute('aria-disabled')).toBeNull());
    (document.activeElement as HTMLElement | null)?.blur();
    expect(document.activeElement).toBe(document.body);
    stillShort = false;
    await act(() => qc.invalidateQueries());
    await within(await headline()).findByText('every need is met');
    expect(document.activeElement).toBe(document.body);
  });

  it('says nothing of a funding that was undone before its refresh landed', async () => {
    await setUnallocated(100_000);
    const budget = home();
    const realFund = budget.fundUnderfunded.bind(budget);
    const realRead = budget.getBudget.bind(budget);
    let holding = false;
    let release: () => void = () => undefined;
    const gate = new Promise<void>((r) => { release = r; });
    vi.spyOn(budget, 'fundUnderfunded').mockImplementation(async (...args) => { const r = await realFund(...args); holding = true; return r; });
    vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => { if (holding) await gate; return realRead(...args); });
    try {
      open();
      fireEvent.click(await fundButton());
      const undo = () => within(screen.getByRole('region', { name: 'Month and view' })).getByRole('button', { name: 'Undo' });
      await waitFor(() => expect(undo().getAttribute('aria-disabled')).not.toBe('true'));
      fireEvent.click(undo());
      await act(async () => { holding = false; release(); await gate; });
      // Both answers have landed once Fund it is back and no longer busy (it clears that in a finally, after its toast
      // would have been shown). The toast is one line that the latest message replaces: the funding's own words never
      // follow its undo.
      await waitFor(async () => expect((await fundButton()).getAttribute('aria-disabled')).toBeNull());
      await waitFor(() => expect(toastText()).toMatch(/^Undone: funded \d+ categor(y|ies) in December$/));
    } finally { holding = false; release(); }
  });

  it('closes on Escape, which it keeps from the page, sends nothing and puts the focus back on Fund it', async () => {
    const fund = spyFund();
    open();
    const d = await openBox();
    expect(fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'Escape' })).toBe(false);
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(await fundButton());
    expect(fund).not.toHaveBeenCalled();
  });

  it('closes when the write target changes', async () => {
    open();
    await openBox();
    // A click event alone (no mousedown), so only the change of mode can close it.
    fireEvent.click(within(await bar()).getByRole('button', { name: 'Plan' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('a refresh that takes From Unallocated away while it is chosen leaves nothing chosen, never All of it, and Enter sends nothing', async () => {
    // The box is open with From Unallocated chosen; then the server's next answer has nothing unallocated to fund from.
    const budget = home();
    const real = budget.getBudget.bind(budget);
    let emptied = false;
    vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => {
      const b = await real(...args);
      return emptied ? { ...b, fund: { ...b.fund, fromUnallocatedCents: 0 } } : b;
    });
    const fund = spyFund();
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ mode: 'now', layout: 'list' }));
    render(
      <QueryClientProvider client={client}>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
          <App />
        </MemoryRouter>
      </QueryClientProvider>,
    );
    const d = await openBox();
    expect(selected(d)).toEqual(['From Unallocated: funds $342.00']);
    emptied = true;
    await act(() => client.invalidateQueries());
    await waitFor(() => expect(optionTexts(d)).toEqual([HOLIDAY, GIFTS, ALL]));
    expect(screen.getByRole('dialog')).toBe(d);
    expect(selected(d)).toEqual([]);
    const list = within(d).getByRole('listbox');
    expect(list.getAttribute('aria-activedescendant')).toBeNull();
    fireEvent.keyDown(list, { key: 'Enter' });
    fireEvent.click(within(d).getByRole('button', { name: 'Fund' }), { detail: 1 });
    expect(fund).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBe(d);
  });

  it('offers a category’s spare as capped by a later month that takes money back out of it', async () => {
    // February takes 1,500.00 back out of Holiday's 1,840.00 and then holds 340.00 against its 300.00, so December may give 40.00.
    server.api = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'holiday', month: '2027-02', cents: -150_000 }] });
    open();
    await setUnallocated(10_000);
    const box = await openBox();
    expect(optionTexts(box)).toContain('From Later: Holiday: $40.00 spare');
    expect(optionTexts(box)).not.toContain(HOLIDAY);
  });

  it('takes every figure from the server’s fund object', async () => {
    const budget = home();
    const real = budget.getBudget.bind(budget);
    vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => ({ ...(await real(...args)), fund: { underfundedCents: 12_300, fromUnallocatedCents: 4_500, untilPay: null } }));
    open();
    const head = within(await headline());
    expect(await head.findByText('$123.00')).toBeTruthy();
    const d = await openBox();
    expect(within(d).getByRole('heading').textContent).toBe('Fund $123.00 underfunded');
    expect(optionTexts(d)[0]).toBe('From Unallocated: funds $45.00');
  });
});
