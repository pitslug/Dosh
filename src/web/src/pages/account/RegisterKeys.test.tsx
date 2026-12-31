import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import type { Api, BudgetApi } from '../../api/api';
import { recording, replacing } from '../../testApi';

// The edit row's keyboard flow (owner, 1 December 2026; mockups/register.html): Enter or Tab moves to the next box, Enter
// in Out or In saves, Ctrl+Enter saves from anywhere, Escape closes a list and then cancels. Choosing a payee fills in its
// top suggestion and moves on to Category with its list open; a card payment or a transfer with no category moves to
// Note. The whole app against the invented server; writes are recorded.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');

interface Write { method: string; args: unknown[] }
let writes: Write[] = [];
/** What payee searches have been answered, in this test: a payee's suggestions arrive with the search. */
let searched: string[] = [];
const WRITES = new Set<keyof BudgetApi>(['createTransaction', 'updateTransaction', 'bulkTransactions', 'deleteTransaction']);
const recordingWithSearches = (api: Api) => replacing(recording(api, WRITES, (w) => writes.push(w)), (method, real) => method === 'searchPayees'
  ? async (...args) => { const list = searched; const r = await real(...args); list.push(String(args[0])); return r; }
  : undefined);

function open(account = 'everyday') {
  openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`);
}

let plain: Api;
beforeEach(() => { sessionStorage.clear(); writes = []; searched = []; plain = createFixtureApi({ signedIn: true }); server.api = recordingWithSearches(plain); });
afterEach(() => { cleanup(); localStorage.clear(); });

const ready = () => waitFor(() => expect(document.querySelector('td[title="Living: Fuel"]')).toBeTruthy());
const key = (k: string, init: KeyboardEventInit = {}) => fireEvent.keyDown(document.activeElement ?? document.body, { key: k, ...init });
const typeHere = (value: string) => fireEvent.change(document.activeElement as HTMLElement, { target: { value } });
const focused = () => document.activeElement as HTMLInputElement;
const name = () => focused().getAttribute('aria-label') ?? '';
const selectedAll = () => [focused().selectionStart, focused().selectionEnd].join() === [0, focused().value.length].join();
const highlighted = () => {
  const id = focused().getAttribute('aria-activedescendant');
  return id ? document.getElementById(id)?.querySelector('span')?.textContent ?? null : null;
};
const rowOf = async (label: RegExp) => (await screen.findByRole('checkbox', { name: label })).closest('tr') as HTMLElement;
const clickTwice = async (label: RegExp) => { const row = await rowOf(label); fireEvent.click(row); fireEvent.click(row); };
const stored = async (payee: string) => (await plain.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.filter((t) => t.payeeName === payee);

describe('a new row from the keyboard', () => {
  it('goes Payee, Category, Note, Out with Enter, and Enter on Out saves', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Corner');
    await waitFor(() => expect(highlighted()).toBe('Corner Fruit Shop'));
    key('Enter');
    // The payee's top suggestion is filled in, and Category has the focus, its text selected, its list open on it.
    await waitFor(() => expect(name()).toMatch(/^Category, new transaction/));
    expect(focused().value).toBe('Living: Groceries');
    expect(selectedAll()).toBe(true);
    expect(focused().getAttribute('aria-expanded')).toBe('true');
    expect(highlighted()).toBe('Living: Groceries');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Note, new transaction/));
    typeHere('apples');
    key('Enter');
    expect(name()).toMatch(/^Amount out, new transaction/);
    expect(writes).toHaveLength(0);
    typeHere('4.20');
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'createTransaction', args: [expect.objectContaining({ payeeName: 'Corner Fruit Shop', categoryId: 'groceries', memo: 'apples', amountCents: -420 })] });
  });

  it('Enter in Date, Payee, Category or Note only moves on; Enter in In saves', async () => {
    open();
    await ready();
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    const date = await screen.findByLabelText(/^Date, new transaction/);
    (date as HTMLInputElement).focus();
    key('Enter');
    expect(name()).toMatch(/^Payee, new transaction/);
    key('Escape');
    typeHere('Seaside Deli');
    key('Escape');
    key('Enter');
    expect(name()).toMatch(/^Category, new transaction/);
    typeHere('Living: Groceries');
    key('Escape');
    key('Enter');
    expect(name()).toMatch(/^Note, new transaction/);
    key('Enter');
    expect(name()).toMatch(/^Amount out, new transaction/);
    key('Enter');
    // Enter on an empty Out still saves: the row's refusal says what is missing, and nothing is sent.
    await screen.findByRole('alert');
    expect(writes).toHaveLength(0);
    fireEvent.change(screen.getByRole('textbox', { name: /^Amount in, new transaction/ }), { target: { value: '7' } });
    screen.getByRole('textbox', { name: /^Amount in, new transaction/ }).focus();
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
  });

  it('Ctrl+Enter saves from any box', async () => {
    open();
    await ready();
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Seaside Deli');
    fireEvent.change(screen.getByRole('combobox', { name: /^Category, new transaction/ }), { target: { value: 'Living: Groceries' } });
    fireEvent.change(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), { target: { value: '3' } });
    screen.getByRole('combobox', { name: /^Payee, new transaction/ }).focus();
    key('Enter', { ctrlKey: true });
    await waitFor(() => expect(writes).toHaveLength(1));
  });

  it('a payee with no history moves to Category with its list open and fills nothing', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Zebra Finch Florist');
    expect(highlighted()).toBe('Add "Zebra Finch Florist"');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Category, new transaction/));
    expect(focused().value).toBe('');
    expect(focused().getAttribute('aria-expanded')).toBe('true');
    expect((screen.getByRole('combobox', { name: /^Payee, new transaction/ }) as HTMLInputElement).value).toBe('Zebra Finch Florist');
  });

  it('a card payment, or a transfer with no budget effect, moves straight to Note', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Payment: Credit card');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Note, new transaction/));
    screen.getByRole('combobox', { name: /^Payee, new transaction/ }).focus();
    typeHere('Transfer: Bills account');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Note, new transaction/));
  });

  it('a loan payment moves to Note, its category the loan\'s payment category shown as words (owner, 4 December 2026)', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Payment: Home loan');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Note, new transaction/));
    expect(screen.queryByRole('combobox', { name: /^Category, new transaction/ })).toBeNull();
    expect(document.querySelector('.reg tr.editing .words')?.textContent).toBe('Home loan repayment');
  });

  it('a transfer with a tracking account moves to Category', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Transfer: Super, Alex');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Category, new transaction/));
  });

  it('never replaces a category the person chose', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    category.focus();
    typeHere('Later: Holiday');
    key('Enter');
    screen.getByRole('combobox', { name: /^Payee, new transaction/ }).focus();
    typeHere('Corner');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Category, new transaction/));
    expect(focused().value).toBe('Later: Holiday');
  });
});

describe('a row waiting for approval', () => {
  it('is categorised and approved with Enter on Payee, Category, Note and the amount', async () => {
    open();
    await clickTwice(/^Select Harvest Lane Grocer, −\$167\.30/);
    await waitFor(() => expect(name()).toMatch(/^Payee, Harvest Lane Grocer/));
    await waitFor(() => expect(highlighted()).toBe('Harvest Lane Grocer'));
    await waitFor(() => expect(searched).toContain('Harvest Lane Grocer'));
    await act(async () => { await new Promise((r) => setTimeout(r, 20)); });
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Category, Harvest Lane Grocer/));
    expect(focused().value).toBe('Living: Groceries');
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Note, Harvest Lane Grocer/));
    key('Enter');
    expect(name()).toMatch(/^Amount out, Harvest Lane Grocer/);
    expect(writes).toHaveLength(0);
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'groceries', approveIfReady: true });
    expect(await screen.findByText('Saved and approved')).toBeTruthy();
    const [grocer] = (await stored('Harvest Lane Grocer')).filter((t) => t.amountCents === -16730);
    expect(grocer?.needsApproval).toBe(false);
  });

  it('a suggestion is changed with the arrows', async () => {
    open();
    await clickTwice(/^Select Harvest Lane Grocer, −\$167\.30/);
    await waitFor(() => expect(highlighted()).toBe('Harvest Lane Grocer'));
    await waitFor(() => expect(searched).toContain('Harvest Lane Grocer'));
    await act(async () => { await new Promise((r) => setTimeout(r, 20)); });
    key('Enter');
    await waitFor(() => expect(name()).toMatch(/^Category, Harvest Lane Grocer/));
    key('ArrowDown');
    expect(highlighted()).toBe('Living: Household');
    key('Enter');
    expect((screen.getByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }) as HTMLInputElement).value).toBe('Living: Household');
  });
});

describe('a split', () => {
  it('Enter on a line\'s last box moves to the next line; Enter on the split\'s last box saves', async () => {
    open();
    await ready();
    key('n');
    await waitFor(() => expect(name()).toMatch(/^Payee, new transaction/));
    typeHere('Seaside Deli');
    key('Escape');
    fireEvent.change(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), { target: { value: '10' } });
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    category.focus();
    typeHere('Split');
    key('Enter');
    await waitFor(() => expect(name()).toBe('Category, line 1'));
    typeHere('Living: Groceries');
    key('Escape');
    fireEvent.change(screen.getByRole('textbox', { name: 'Amount out, line 1' }), { target: { value: '6' } });
    screen.getByRole('textbox', { name: 'Amount in, line 1' }).focus();
    key('Enter');
    expect(name()).toBe('Category, line 2');
    typeHere('Living: Household');
    key('Escape');
    fireEvent.change(screen.getByRole('textbox', { name: 'Amount out, line 2' }), { target: { value: '4' } });
    screen.getByRole('textbox', { name: /^Amount out, new transaction/ }).focus();
    key('Enter');
    expect(writes).toHaveLength(0);
    screen.getByRole('textbox', { name: 'Amount in, line 2' }).focus();
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ splits: [{ categoryId: 'groceries', amountCents: -600 }, { categoryId: 'household', amountCents: -400 }] });
  });
});

describe('the edit row', () => {
  it('is one line, a refusal in a thin row beneath it, then its buttons', async () => {
    open();
    await ready();
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    const save = await screen.findByRole('button', { name: 'Save' });
    const acts = save.parentElement as HTMLElement;
    expect(acts.className).toBe('acts');
    expect([...acts.children].map((b) => b.textContent)).toEqual(['Save', 'Save & Add', 'Cancel']);
    expect(save.closest('tr')?.className).toBe('editing acting cur');
    const row = screen.getByRole('combobox', { name: /^Payee, new transaction/ }).closest('tr');
    expect(row?.className).toBe('editing cur');
    fireEvent.click(save);
    const alert = await screen.findByRole('alert');
    const beneath = alert.closest('tr') as HTMLTableRowElement;
    expect(beneath.className).toBe('editing problem cur');
    expect(beneath.previousElementSibling).toBe(row);
    // Note, Out and In draw a thin line when focused; Payee, Category and Date show their list or calendar instead.
    expect(screen.getByRole('textbox', { name: /^Note, new transaction/ }).className).toBe('ring');
    expect(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }).className).toBe('ring');
    expect(screen.getByRole('combobox', { name: /^Payee, new transaction/ }).className).toBe('');
  });

  it('takes the mock-up\'s quiet boxes, and nothing else in the client restyles them', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const client = fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');
    const app = fs.readFileSync(`${cwd}/src/styles/app.css`, 'utf8');
    for (const line of [
      '.reg input[type=text] { width: 100%; height: 26px; padding: 0 5px; border: 1px solid var(--line); border-radius: 4px; background: #fff; }',
      '.reg tr.editing input[type=text]:focus, .reg tr.editing input[type=text]:focus-visible { outline: none; }',
      '.reg tr.editing input.ring:focus { border-color: var(--now); }',
      // A split's lines included: every edit row but the refusal line beneath is 33 px.
      '@media (min-width: 761px) { .reg tbody tr.editing:not(.problem) { height: 33px; } }',
    ]) expect(client).toContain(line);
    expect(app).not.toMatch(/\.reg tr\.editing input[^{]*\{[^}]*border: 1px solid var\(--now\)/);
    expect(app).not.toMatch(/\.reg tr\.editing td \{[^}]*vertical-align: top/);
  });
});
