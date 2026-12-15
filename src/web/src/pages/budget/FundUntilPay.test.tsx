import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { FundUntilPay } from '../../api/types';
import { ApiError } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The headline's Fund until next pay (owner, 6 December 2026; SPEC 4.9): the whole app against the invented server, fresh for
// each test. The invented today is Thursday 10 December; Jordan's pay on Thursday 17 December is the soonest.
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

function open(month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ mode: 'now', layout: 'list' }));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}

/** Every read answers with these until-pay figures (or the getter's, read on each read), the rest as the invented server has it. */
function withUntilPay(untilPay: FundUntilPay | null | (() => FundUntilPay | null)) {
  const budget = home();
  const real = budget.getBudget.bind(budget);
  vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => {
    const b = await real(...args);
    return { ...b, fund: { ...b.fund, untilPay: typeof untilPay === 'function' ? untilPay() : untilPay } };
  });
}

const PERIOD = { payName: 'Jordan', payDate: '2026-12-17', throughDate: '2026-12-16' };
const headline = () => screen.findByRole('region', { name: 'Headline figures' });
// Undo and Redo sit in the header's second row (SPEC 4.30).
const bar = () => screen.findByRole('region', { name: 'Month and view' });
const toastText = () => document.getElementById('toast')?.textContent ?? '';
const fundPayButton = async () => within(await headline()).findByRole('button', { name: 'Fund until next pay' });
const spyFund = () => vi.spyOn(home(), 'fundUntilPay');
const optionTexts = (d: HTMLElement) => within(d).getAllByRole('option').map((o) => o.textContent);
const selected = (d: HTMLElement) => within(d).getAllByRole('option').filter((o) => o.getAttribute('aria-selected') === 'true').map((o) => o.textContent);

describe('Fund until next pay in the headline', () => {
  it('says what is needed before the next pay and the server’s figure, with Fund, from the invented server’s own read', async () => {
    const read = await home().getBudget('2026-12', 'month', 'now');
    const until = read.fund.untilPay;
    expect(until).toMatchObject(PERIOD);
    expect(until?.totalCents).toBeGreaterThan(0);
    open();
    const head = within(await headline());
    const fact = (await head.findByText(/^Needed before/)).closest('.fact') as HTMLElement;
    expect(fact.querySelector('span')?.textContent).toBe('Needed before Thu, 17 Dec');
    expect(fact.textContent).not.toContain('until then');
    expect(within(fact).getByRole('button', { name: 'Fund until next pay' }).classList.contains('linkbtn')).toBe(true);
  });

  it('with nothing to add says so, as Underfunded does, with no Fund (owner, 6 December 2026)', async () => {
    withUntilPay({ ...PERIOD, totalCents: 0, fromUnallocatedCents: 0 });
    open();
    const head = within(await headline());
    const fact = (await head.findByText('Needed before Thu, 17 Dec')).closest('.fact') as HTMLElement;
    expect([...fact.children].map((c) => c.textContent)).toEqual(['Needed before Thu, 17 Dec', 'Nothing', 'funded until next pay']);
    expect(within(fact).queryByRole('button')).toBeNull();
  });

  it('is not shown when the server offers nothing (no pay set up)', async () => {
    withUntilPay(null);
    open();
    await within(await headline()).findByRole('button', { name: 'Fund it' });
    expect(screen.queryByText(/^Needed before/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Fund until next pay' })).toBeNull();
  });

  it('a press that funds everything gives the focus to the fact, which now says it is funded', async () => {
    let until: FundUntilPay = { ...PERIOD, totalCents: 12_000, fromUnallocatedCents: 12_000 };
    withUntilPay(() => until);
    const budget = home();
    const real = budget.fundUntilPay.bind(budget);
    spyFund().mockImplementation(async (...args) => {
      const r = await real(...args);
      until = { ...PERIOD, totalCents: 0, fromUnallocatedCents: 0 };
      return r;
    });
    open();
    const button = await fundPayButton();
    button.focus();
    fireEvent.click(button);
    const head = within(await headline());
    const fact = (await head.findByText('funded until next pay')).closest('.fact') as HTMLElement;
    await waitFor(() => expect(document.activeElement).toBe(fact));
  });

  it('funds at once, with no box, when Unallocated covers it all', async () => {
    withUntilPay({ ...PERIOD, totalCents: 12_000, fromUnallocatedCents: 12_000 });
    const fund = spyFund().mockImplementation(() => new Promise(() => undefined));
    open();
    fireEvent.click(await fundPayButton());
    await waitFor(() => expect(fund).toHaveBeenCalledTimes(1));
    expect(fund).toHaveBeenCalledWith('2026-12', 'now', false);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('otherwise opens the same purse box, headed by its total, and sends below zero only after an arrow to All of it', async () => {
    withUntilPay({ ...PERIOD, totalCents: 50_000, fromUnallocatedCents: 34_200 });
    const fund = spyFund().mockImplementation(() => new Promise(() => undefined));
    open();
    fireEvent.click(await fundPayButton());
    const d = await screen.findByRole('dialog', { name: /^Fund / });
    expect(within(d).getByRole('heading').textContent).toBe('Fund $500.00 until next pay');
    expect(optionTexts(d)[0]).toBe('From Unallocated: funds $342.00');
    expect(optionTexts(d).at(-1)).toBe('All of it: takes Unallocated below zero');
    expect(selected(d)).toEqual(['From Unallocated: funds $342.00']);
    const list = within(d).getByRole('listbox');
    for (let i = 0; i < optionTexts(d).length; i++) fireEvent.keyDown(list, { key: 'ArrowDown' });
    expect(selected(d)).toEqual(['All of it: takes Unallocated below zero']);
    fireEvent.keyDown(list, { key: 'Enter' });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', 'now', true));
    expect(fund).toHaveBeenCalledTimes(1);
  });

  it('sends fromCategoryId for a category choice, and the toast and the undo label come from the answer', async () => {
    withUntilPay({ ...PERIOD, totalCents: 50_000, fromUnallocatedCents: 34_200 });
    const fund = spyFund();
    open();
    fireEvent.click(await fundPayButton());
    const d = await screen.findByRole('dialog', { name: /^Fund / });
    fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'ArrowDown' });
    expect(selected(d)).toEqual(['From Later: Holiday: $1,540.00 spare']);
    fireEvent.keyDown(within(d).getByRole('listbox'), { key: 'Enter' });
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2026-12', 'now', false, 'holiday'));
    const answer = await fund.mock.results[0]?.value;
    const n = answer.funded.length as number;
    await waitFor(() => expect(toastText()).toMatch(/^Allocated \$[\d,.]+ across \d+ categor(y|ies) from Holiday, through Wed, 16 Dec\.$/));
    const second = within(await bar());
    await waitFor(() => expect(second.getByRole('button', { name: 'Undo' }).getAttribute('title'))
      .toContain(`funded ${n} ${n === 1 ? 'category' : 'categories'} from Holiday until next pay`));
  });

  it('a refused press shows the server’s words and reads the budget again, so a stale offer does not stay on screen', async () => {
    withUntilPay({ ...PERIOD, totalCents: 12_000, fromUnallocatedCents: 12_000 });
    const reads = vi.mocked(home().getBudget);
    const words = 'There is no pay in the next 12 months to fund until. Set one up in Income first.';
    spyFund().mockRejectedValue(new ApiError(409, words, null, 'fund_until_pay_no_pay'));
    open();
    const button = await fundPayButton();
    const before = reads.mock.calls.length;
    fireEvent.click(button);
    await waitFor(() => expect(toastText()).toBe(words));
    await waitFor(() => expect(reads.mock.calls.length).toBeGreaterThan(before));
  });

  it('is not offered in another month', async () => {
    open('2027-01');
    await within(await bar()).findByRole('button', { name: 'Undo' });
    expect(screen.queryByText(/^Needed before/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Fund until next pay' })).toBeNull();
  });
});
