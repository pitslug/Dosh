import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError, type Api, type BudgetApi } from '../api/api';
import type { LoanAtBank, UpdateAccountRequest } from '../api/types';
import type { FixtureOptions } from '../api/fixtures';

// Loan details and its rate history (docs/SPEC.md 4.25; mockups/loan-details.html), in the whole app against the invented
// server, fresh for each test. The household's home loan has four rates, the last 5.50% from 1 October 2026.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api, fixtureToday: '2026-12-10' };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { App } = await import('../App');
const { keys } = await import('../queries');

const B = FIXTURE_BUDGET_ID;
const ID = '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6';
let qc: QueryClient;
let b: BudgetApi;
let sent: UpdateAccountRequest[];

/** The invented server, with the account writes noted and `over` in place of its own answers. */
function start(options: FixtureOptions = {}, over: Partial<BudgetApi> = {}) {
  const real = createFixtureApi({ signedIn: true, viewer: 'admin', bankFeed: { keys: 'ready', clientId: `app-${ID}`, appId: ID }, ...options });
  const inner = real.forBudget(B);
  b = { ...inner, updateAccount: (id, body) => { sent.push(body); return inner.updateAccount(id, body); }, ...over };
  server.api = { ...real, forBudget: (id) => (id === B ? b : real.forBudget(id)) };
}
/** Links the home loan to one of the invented bank's accounts. */
async function link() {
  const choice = (await b.listBankAccounts())[0];
  if (!choice) throw new Error('no bank account');
  await b.linkBank('mortgage', { connectionId: choice.connectionId, bankAccountId: choice.bankAccountId, startDate: '2026-12-01' });
}
async function page(id = 'mortgage') {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}><MemoryRouter initialEntries={[`/b/${B}/accounts/${id}`]}><App /></MemoryRouter></QueryClientProvider>,
  );
  await waitFor(() => { if (!document.querySelector('.acct-head h1')) throw new Error('no account yet'); });
}
/** The item, failing the test when it is missing. */
function must<T>(v: T | null | undefined): T {
  if (v === undefined || v === null) throw new Error('missing');
  return v;
}
const press = (el: HTMLElement) => { el.focus(); fireEvent.click(el); };
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const details = () => screen.findByRole('dialog', { name: 'Home loan details' });
async function open() {
  await page();
  press(button('Loan details'));
  await details();
}
async function openRates() {
  await open();
  press(button('Rate history'));
  return screen.findByRole('dialog', { name: 'Home loan rate history' });
}
const box = (label: string) => screen.getByLabelText(label) as HTMLInputElement;
const type = (label: string, value: string) => fireEvent.change(box(label), { target: { value } });
const save = () => press(button('Save changes'));
const toast = () => document.querySelector('#toast')?.textContent;
const settled = () => waitFor(() => { if (qc.isFetching()) throw new Error('still reading'); });

beforeEach(() => { sessionStorage.clear(); sent = []; start(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Loan details', () => {
  it('opens from a button beside Reconcile on a loan only, and gives the focus back to it', async () => {
    await open();
    expect([box('Interest rate').value, box('Repayment').value, box('How often').value, box('Next repayment').value, box('Offset account').value])
      .toEqual(['5.50', '3200.00', 'monthly', '2026-12-21', 'offset']);
    expect(document.activeElement).toBe(box('Interest rate'));
    type('Repayment', '1.00');
    fireEvent.keyDown(box('Repayment'), { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(button('Loan details'));
    press(button('Loan details'));
    expect(box('Repayment').value).toBe('3200.00');
    expect(sent).toEqual([]);
    cleanup();
    await page('everyday');
    expect(screen.queryByRole('button', { name: 'Loan details' })).toBeNull();
  });

  it('saves only what changed: the next repayment only when it was moved, and nothing when nothing was', async () => {
    await open();
    save();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(sent).toEqual([]);

    press(button('Loan details'));
    type('Repayment', '3300');
    save();
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(toast()).toBe('Home loan saved');
    expect(sent).toEqual([{ loan: { repaymentCents: 330000, frequency: 'monthly', offsetAccountId: 'offset' } }]);

    press(button('Loan details'));
    expect(box('Repayment').value).toBe('3300.00');
    type('Next repayment', '2026-12-28');
    save();
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.loan).toMatchObject({ nextDue: '2026-12-28' });
    expect(sent[1]).not.toHaveProperty('rateFrom');
  });

  it('asks when a new rate applies from only once the rate differs, beginning at today', async () => {
    await open();
    expect(screen.queryByLabelText('New rate applies from')).toBeNull();
    type('Interest rate', '5.5');
    expect(screen.queryByLabelText('New rate applies from')).toBeNull();
    type('Interest rate', '5.24');
    expect(box('New rate applies from').value).toBe('2026-12-10');
    type('New rate applies from', '');
    save();
    expect(toast()).toBe('Enter the date the new rate applies from');
    type('New rate applies from', '2026-12-01');
    save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ loan: { rateBasisPoints: 524, repaymentCents: 320000, frequency: 'monthly', offsetAccountId: 'offset' }, rateFrom: '2026-12-01' });
    expect((await b.listLoanRates('mortgage')).at(-1)).toMatchObject({ fromDate: '2026-12-01', rateBasisPoints: 524 });
  });

  it('refuses what it cannot read and shows the server\'s refusal, keeping what was typed', async () => {
    start({}, { updateAccount: () => Promise.reject(new ApiError(400, 'The server\'s own words.')) });
    await open();
    type('Interest rate', 'lots');
    save();
    expect(toast()).toBe('Enter the rate, the repayment and the next repayment date');
    type('Interest rate', '5.50');
    type('Repayment', '10');
    save();
    await waitFor(() => expect(toast()).toBe('The server\'s own words.'));
    expect(box('Repayment').value).toBe('10');
  });

  it('gives a loan with no details its first terms, the date among them', async () => {
    const real = createFixtureApi({ signedIn: true }).forBudget(B);
    start({}, {
      listAccounts: async () => (await real.listAccounts()).map((a) => (a.id === 'mortgage' ? { ...a, loan: null } : a)),
      updateAccount: (_id, body) => { sent.push(body); return real.listAccounts().then((l) => must(l.find((a) => a.id === 'mortgage'))); },
    });
    await open();
    expect(box('Interest rate').value).toBe('');
    type('Interest rate', '6');
    type('Repayment', '1000');
    save();
    expect(toast()).toBe('Enter the rate, the repayment and the next repayment date');
    type('Next repayment', '2027-01-05');
    save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ loan: { rateBasisPoints: 600, repaymentCents: 100000, frequency: 'monthly', nextDue: '2027-01-05', offsetAccountId: null }, rateFrom: '2026-12-10' });
  });

  it('keeps what was typed when the accounts are read again, and the rest follows', async () => {
    await open();
    type('Repayment', '1234.56');
    await b.updateAccount('mortgage', { loan: { rateBasisPoints: 550, repaymentCents: 400000, frequency: 'weekly', offsetAccountId: null } });
    sent = [];
    await qc.invalidateQueries({ queryKey: keys.accounts(B) });
    await waitFor(() => expect(box('How often').value).toBe('weekly'));
    expect(box('Repayment').value).toBe('1234.56');
    save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.loan).toEqual({ repaymentCents: 123456, frequency: 'weekly', offsetAccountId: null });
  });

  it('never sends back the rate of a box left alone, even one somebody else has changed since', async () => {
    await open();
    await b.addLoanRate('mortgage', { fromDate: '2026-12-10', rateBasisPoints: 510 });
    type('Repayment', '3300');
    save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ loan: { repaymentCents: 330000, frequency: 'monthly', offsetAccountId: 'offset' } });
    expect((await b.listAccounts()).find((a) => a.id === 'mortgage')?.loan?.rateBasisPoints).toBe(510);
  });

  it('says so when the rate saved is not today\'s', async () => {
    const saveRate = async (rate: string, from: string) => {
      type('Interest rate', rate);
      type('New rate applies from', from);
      save();
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
      return toast();
    };
    await open();
    expect(await saveRate('5.24', '2026-12-10')).toBe('Home loan saved');
    // Yet to start, behind a later one, and nothing written because it was in force by then.
    for (const [rate, from] of [['5.00', '2027-01-01'], ['5.90', '2025-05-01'], ['6.25', '2024-06-01']] as const) {
      press(button('Loan details'));
      expect(await saveRate(rate, from)).toBe('Home loan saved. Today’s rate is still 5.24%: see Rate history.');
    }
    expect((await b.listLoanRates('mortgage')).map((r) => r.fromDate)).not.toContain('2024-06-01');
  });

  it('follows the history in a rate box left alone', async () => {
    const win = await openRates();
    fireEvent.change(within(win).getByLabelText('Add a rate'), { target: { value: '5.10' } });
    fireEvent.change(within(win).getByLabelText('From'), { target: { value: '2026-12-10' } });
    press(within(win).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(box('Interest rate').value).toBe('5.10'));
    press(button('Done'));
    type('Repayment', '3300');
    save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ loan: { repaymentCents: 330000, frequency: 'monthly', offsetAccountId: 'offset' } });
  });

  it('does nothing with a held Enter', async () => {
    await open();
    expect(fireEvent.keyDown(box('Interest rate'), { key: 'Enter', repeat: true })).toBe(false);
  });
});

describe('Edit account on a loan', () => {
  async function edit(name = 'Home loan') {
    fireEvent.contextMenu(await screen.findByRole('link', { name: new RegExp(`^${name}`) }));
    return screen.findByRole('dialog', { name: `Edit ${name}` });
  }

  it('shows the details in a line and never sends them', async () => {
    await page();
    const win = await edit();
    expect(win.querySelector('.ldline')?.textContent).toContain('5.50% a year · $3,200.00 monthly · next 21 Dec 2026');
    expect(within(win).queryByLabelText(/Interest rate/)).toBeNull();
    fireEvent.change(within(win).getByLabelText('Name'), { target: { value: 'House loan' } });
    press(within(win).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(sent).toEqual([{ name: 'House loan' }]));
  });

  it('opens Loan details over it: Escape closes that alone, what was typed stays and the focus comes back', async () => {
    await page();
    const win = await edit();
    fireEvent.change(within(win).getByLabelText('Name'), { target: { value: 'House loan' } });
    press(within(win).getByRole('button', { name: 'Loan details' }));
    const inner = await details();
    press(within(inner).getByRole('button', { name: 'Rate history' }));
    const rates = await screen.findByRole('dialog', { name: 'Home loan rate history' });
    fireEvent.keyDown(within(rates).getByLabelText('Add a rate'), { key: 'Escape' });
    expect(screen.queryByRole('dialog', { name: 'Home loan rate history' })).toBeNull();
    expect(document.activeElement).toBe(within(inner).getByRole('button', { name: 'Rate history' }));
    fireEvent.keyDown(within(inner).getByLabelText('Repayment'), { key: 'Escape' });
    expect(screen.queryByRole('dialog', { name: 'Home loan details' })).toBeNull();
    expect((within(win).getByLabelText('Name') as HTMLInputElement).value).toBe('House loan');
    expect(document.activeElement).toBe(within(win).getByRole('button', { name: 'Loan details' }));
  });

  it('says there are no details yet when there are none', async () => {
    const real = createFixtureApi({ signedIn: true }).forBudget(B);
    start({}, { listAccounts: async () => (await real.listAccounts()).map((a) => (a.id === 'mortgage' ? { ...a, loan: null } : a)) });
    await page();
    expect((await edit()).querySelector('.ldline span')?.textContent).toBe('No loan details yet');
  });

  it('still asks for the terms when adding a loan, or making another kind of account one', async () => {
    await page();
    press(button(/Add account/));
    let win = await screen.findByRole('dialog', { name: 'Add an account' });
    fireEvent.change(within(win).getByLabelText('Kind of account'), { target: { value: 'loan' } });
    expect(within(win).getByLabelText('Interest rate, % a year')).toBeTruthy();
    fireEvent.keyDown(win, { key: 'Escape' });

    const jar = await b.createAccount({ name: 'Jar', group: 'cash', openingCents: 0, asAt: '2026-12-01' });
    await qc.invalidateQueries({ queryKey: keys.accounts(B) });
    win = await edit(jar.name);
    fireEvent.change(within(win).getByLabelText('Kind of account'), { target: { value: 'loan' } });
    fireEvent.change(within(win).getByLabelText('Interest rate, % a year'), { target: { value: '7' } });
    fireEvent.change(within(win).getByLabelText('Repayment'), { target: { value: '50' } });
    fireEvent.change(within(win).getByLabelText('Next repayment'), { target: { value: '2027-01-05' } });
    press(within(win).getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ name: 'Jar', group: 'loan', loan: { rateBasisPoints: 700, repaymentCents: 5000, frequency: 'monthly', nextDue: '2027-01-05', offsetAccountId: null } });
  });
});

describe('Rate history', () => {
  const rows = () => [...document.querySelectorAll('.ratelist tr')].map((r) => `${r.children[0]?.textContent} ${r.children[1]?.textContent}`);

  it('draws the rates as a stepped line and lists them newest first', async () => {
    await openRates();
    expect(await screen.findByRole('img', { name: 'Interest rate from 6.25% on 1 Mar 2024 to 5.50% now' })).toBeTruthy();
    expect(rows()).toEqual(['5.50% from 1 Oct 2026', '5.75% from 1 Jun 2025', '6.00% from 1 Mar 2025', '6.25% from 1 Mar 2024']);
    // One move, three steps, and on to today.
    expect(document.querySelector('.ratechart path')?.getAttribute('d')).toMatch(/^M[\d.]+ [\d.]+(H[\d.]+V[\d.]+){3}H[\d.]+$/);
    expect(document.activeElement).toBe(box('Add a rate'));
  });

  it('does not call a rate that has not started the rate now', async () => {
    const real = createFixtureApi({ signedIn: true }).forBudget(B);
    start({}, { listLoanRates: async (id) => (await real.listLoanRates(id)).slice(-1).map((r) => ({ ...r, fromDate: '2027-01-01' })) });
    await openRates();
    expect((await screen.findByRole('img')).getAttribute('aria-label')).toBe('Interest rate 5.50% from 1 Jan 2027');
    expect(document.querySelector('.ratechart')?.textContent).not.toContain('now');
  });

  it('names the rate and its start where it is pointed at', async () => {
    await openRates();
    await screen.findByRole('img');
    const hit = must(document.querySelector('.ratechart .hit'));
    hit.getBoundingClientRect = () => ({ left: 0, width: 1000, top: 0, height: 100, right: 1000, bottom: 100, x: 0, y: 0, toJSON: () => '' });
    const tip = () => document.querySelector('.ratechart .tip')?.textContent;
    fireEvent.mouseMove(hit, { clientX: 5, clientY: 10 });
    expect(tip()).toBe('6.25% from 1 Mar 2024');
    fireEvent.mouseMove(hit, { clientX: 999, clientY: 10 });
    expect(tip()).toBe('5.50% from 1 Oct 2026');
    fireEvent.mouseLeave(hit);
    expect(tip()).toBeUndefined();
  });

  it('adds a rate at once, and a refusal keeps what was typed', async () => {
    const win = await openRates();
    await screen.findByRole('img');
    press(within(win).getByRole('button', { name: 'Add' }));
    expect(toast()).toBe('Enter a rate and the date it starts');
    type('Add a rate', '101');
    type('From', '2026-12-01');
    press(within(win).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(toast()).toBe('A loan rate must be between 0% and 100%.'));
    expect(box('Add a rate').value).toBe('101');
    type('Add a rate', '5.1');
    press(within(win).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(rows()[0]).toBe('5.10% from 1 Dec 2026'));
    await settled();
    expect(screen.getByRole('img').getAttribute('aria-label')).toMatch(/to 5\.10% now$/);
    expect([box('Add a rate').value, box('From').value]).toEqual(['', '']);
    expect(sent).toEqual([]);
  });

  it('removes one at once, moves the focus on, and keeps the last', async () => {
    await openRates();
    await screen.findByRole('img');
    for (const [name, left] of [['Remove 5.50% from 1 Oct 2026', 3], ['Remove 5.75% from 1 Jun 2025', 2], ['Remove 6.00% from 1 Mar 2025', 1]] as const) {
      press(button(name));
      await waitFor(() => expect(rows()).toHaveLength(left));
      await waitFor(() => expect(document.activeElement).toBe(box('Add a rate')));
    }
    // One rate is a flat line.
    expect(document.querySelector('.ratechart path')?.getAttribute('d')).toMatch(/^M[\d.]+ [\d.]+H[\d.]+$/);
    press(button('Remove 6.25% from 1 Mar 2024'));
    await waitFor(() => expect(toast()).toBe('A loan keeps at least one rate.'));
    expect(rows()).toHaveLength(1);
  });

  it('keeps what was typed when it is read again', async () => {
    await openRates();
    await screen.findByRole('img');
    type('Add a rate', '4.99');
    await b.addLoanRate('mortgage', { fromDate: '2026-11-11', rateBasisPoints: 525 });
    await qc.invalidateQueries({ queryKey: keys.loanRates(B, 'mortgage') });
    await waitFor(() => expect(rows()).toHaveLength(5));
    expect(box('Add a rate').value).toBe('4.99');
  });

  it('reads the list again after a refusal, the focus moving on only from a rate that has gone', async () => {
    await openRates();
    await screen.findByRole('img');
    const gone = must((await b.listLoanRates('mortgage'))[1]);
    await b.removeLoanRate('mortgage', gone.id);
    press(button('Remove 6.00% from 1 Mar 2025'));
    await waitFor(() => expect(toast()).toBe('There is no such rate on this loan.'));
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(document.activeElement).toBe(box('Add a rate'));
    type('Add a rate', '101');
    type('From', '2026-12-01');
    press(button('Add'));
    await waitFor(() => expect(toast()).toBe('A loan rate must be between 0% and 100%.'));
    await settled();
    expect(document.activeElement).toBe(button('Add'));
  });

  it('is never disabled while a change is on its way, only said to be, and sends it once', async () => {
    const real = createFixtureApi({ signedIn: true }).forBudget(B);
    let release = () => {};
    const held = vi.fn(async (id: string, rateId: string) => { await new Promise<void>((r) => { release = r; }); return real.removeLoanRate(id, rateId); });
    start({}, { listLoanRates: real.listLoanRates, removeLoanRate: held });
    await openRates();
    await screen.findByRole('img');
    const remove = button('Remove 5.50% from 1 Oct 2026') as HTMLButtonElement;
    try {
      press(remove);
      fireEvent.click(remove);
      await waitFor(() => expect(remove.getAttribute('aria-disabled')).toBe('true'));
      expect([remove.disabled, (button('Add') as HTMLButtonElement).disabled, button('Add').getAttribute('aria-disabled')]).toEqual([false, false, 'true']);
      expect(document.activeElement).toBe(remove);
      fireEvent.click(remove);
    } finally { release(); }
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(held).toHaveBeenCalledTimes(1);
  });

  it('says so when the rates cannot be read', async () => {
    start({}, { listLoanRates: () => Promise.reject(new ApiError(500, 'No rates today.')) });
    const win = await openRates();
    expect((await within(win).findByRole('alert')).textContent).toBe('No rates today.');
  });
});

describe('Fill in from bank', () => {
  const FILL = 'Fill in from bank';
  const group = () => screen.findByRole('group', { name: 'From your bank' });

  it('is offered only on a loan with a feed, and never to a member', async () => {
    await open();
    expect(screen.queryByRole('button', { name: FILL })).toBeNull();
    cleanup();
    const linked = { loanLinked: true, everydayConnection: 'sharingStopped' } as const;
    start({ bankFeedLinks: linked });
    await open();
    expect(button(FILL)).toBeTruthy();
    cleanup();
    start({ viewer: 'member', bankFeedLinks: linked });
    await open();
    // The feed is there: a member is told it has stopped.
    expect(document.querySelector('.feedstop')?.textContent).toContain('An administrator can fix this.');
    expect(screen.queryByRole('button', { name: FILL })).toBeNull();
  });

  it('lists the bank\'s figures: Use puts one in its box, Same says it is there already, and nothing is saved', async () => {
    await link();
    await open();
    press(button(FILL));
    const g = await group();
    expect([...g.querySelectorAll('tr')].map((r) => r.textContent)).toEqual([
      'Interest rate5.24% variableUse', 'Minimum repayment$2,980.00Use', 'How oftenMonthlySame', 'Next repayment21 Dec 2026Same']);
    expect(g.textContent).toContain('Example Bank · Bills Saver · ••4410. Nothing changes until you save.');
    expect(screen.queryByRole('button', { name: FILL })).toBeNull();
    expect(document.activeElement).toBe(g);

    press(within(g).getByRole('button', { name: 'Use the bank’s interest rate, 5.24% variable' }));
    expect(box('Interest rate').value).toBe('5.24');
    expect(document.activeElement).toBe(box('Interest rate'));
    expect(box('New rate applies from').value).toBe('2026-12-10');
    press(within(g).getByRole('button', { name: 'Use the bank’s minimum repayment, $2,980.00' }));
    expect(box('Repayment').value).toBe('2980.00');
    expect(within(g).queryAllByRole('button')).toEqual([]);
    expect(sent).toEqual([]);
    save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({ loan: { rateBasisPoints: 524, repaymentCents: 298000, frequency: 'monthly', offsetAccountId: 'offset' }, rateFrom: '2026-12-10' });
  });

  it('says the bank gave nothing when it did', async () => {
    const none: LoanAtBank = { rates: [], minRepaymentCents: null, frequency: null, nextRepayment: null };
    start({ bankFeedLinks: { loanAtBank: none } });
    await link();
    await open();
    press(button(FILL));
    expect((await group()).textContent).toContain('The bank gave no details for this loan.');
  });

  it('shows a refusal in the server\'s words and can be tried again', async () => {
    start({ bankFeedLinks: { openfeedDown: true } });
    await link();
    await open();
    type('Repayment', '1234');
    press(button(FILL));
    expect((await screen.findByText('openfeed did not answer. Try again in a few minutes.')).getAttribute('role')).toBe('alert');
    expect(button(FILL)).toBeTruthy();
    expect(box('Repayment').value).toBe('1234');
  });

  it('reads the accounts again after a refusal, which may have stopped the feed', async () => {
    start({ bankFeedLinks: { syncStops: 'sharingStopped' } });
    await link();
    await open();
    press(button(FILL));
    expect(await screen.findByText(/cannot reach its bank account just now/)).toBeTruthy();
    await waitFor(() => expect(document.querySelector('.feedstop')).toBeTruthy());
  });
});
