import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Api, BudgetApi } from '../../api/api';
import { replacing } from '../../testApi';

// A reconciled row's category may change without an unlock (owner, 2 December 2026; SPEC 4.4, ReconciledLock): in the
// account register Edit on a reconciled row asks first (owner, 4 December 2026), and Change category opens the edit row with
// only Category to type in; Unlock and edit is the way to anything else.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');
const { ApiError } = await import('../../api');

let updates: unknown[][] = [];
let previews: unknown[][] = [];
const recording = (api: Api) => replacing(api, (method, real) => {
  const sent = method === 'updateTransaction' ? updates : method === 'previewTransactionMoves' ? previews : null;
  return sent ? (...args) => { sent.push(args); return real(...args); } : undefined;
});

function open(account = 'everyday') {
  openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`);
}

beforeEach(() => { sessionStorage.clear(); updates = []; previews = []; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const grocer = async () => (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ })).closest('tr') as HTMLTableRowElement;
/** A double click: both clicks inside one `act`, so the second reads the first's current row before React draws again. */
const clickTwice = (el: HTMLElement) => act(() => { fireEvent.click(el); fireEvent.click(el); });
/** "Move the allocations too?" beneath the edit row (SPEC 4.4). */
const moves = () => screen.findByRole('group', { name: 'Move past allocations too?' });
/** Edit on a reconciled row opens at once (owner, 8 December 2026): there is no prompt to answer first. */
const changeCategory = async () => { expect(screen.queryByRole('button', { name: 'Change category' })).toBeNull(); };

describe('a reconciled row in the account register', () => {
  it('opens from the Category cell at once, fully editable, and saves the category without an unlock', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
    expect(screen.getByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.getByRole('textbox', { name: /^Note, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.queryByText(/only the category can change/)).toBeNull();
    fireEvent.change(box, { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    // A November row (the fixtures' month is December): Save asks about its allocations first (SPEC 4.4); No sends the change alone.
    fireEvent.click(within(await moves()).getByRole('button', { name: 'No' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'household', moveAllocations: false });
    await waitFor(async () => expect((await grocer()).cells[4]?.textContent).toBe('Living: Household'));
    expect((await grocer()).querySelector('.st.r')).toBeTruthy();
  });

  it('asks beneath the row whether to move a past month’s allocations, in the server’s figures, and sends them with Yes', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const question = await moves();
    expect(question.textContent).toContain('November 2026: $184.20 from Groceries, $184.20 to Household.');
    expect(document.activeElement?.textContent).toBe('Yes');
    expect(updates).toHaveLength(0);
    fireEvent.click(within(question).getByRole('button', { name: 'Yes' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'household', moveAllocations: true });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Saved. Allocations moved.'));
  });

  it('a Save refused while the question is up takes the question away and says why', async () => {
    let refuse = false;
    server.api = replacing(server.api, (method, real) => (method !== 'previewTransactionMoves' ? undefined
      : (...args) => (refuse ? Promise.reject(new ApiError(409, 'Refused for the test')) : real(...args))));
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await moves();
    refuse = true;
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Refused for the test')).toBeTruthy();
    expect(screen.queryByRole('group', { name: 'Move past allocations too?' })).toBeNull();
  });

  it('takes the question away when the row is changed, and asks again on Save; a double click answers nothing, and Cancel sends nothing', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    fireEvent.change(box, { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await moves();
    fireEvent.change(box, { target: { value: 'Living: Fuel' } });
    await waitFor(() => expect(screen.queryByRole('group', { name: 'Move past allocations too?' })).toBeNull());
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const question = await moves();
    expect(question.textContent).toContain('$184.20 to Fuel.');
    fireEvent.click(within(question).getByRole('button', { name: 'Yes' }), { detail: 2 });
    // A key still held from Save never presses Yes or No.
    expect(fireEvent.keyDown(within(question).getByRole('button', { name: 'Yes' }), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(within(question).getByRole('button', { name: 'No' }), { key: ' ', repeat: true })).toBe(false);
    expect(updates).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.querySelectorAll('tr.editing')).toHaveLength(0));
    expect(updates).toHaveLength(0);
  });

  it('asks the server on every Save of an edit, a category named or not, and sends at once when nothing moves', async () => {
    open();
    const row = (await screen.findByRole('checkbox', { name: /^Select Saltbush Kitchen/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(row.cells[5] as HTMLElement);
    fireEvent.change(await screen.findByRole('textbox', { name: /^Note, Saltbush Kitchen/ }), { target: { value: 'Birthday' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(previews).toHaveLength(1);
    expect(previews[0]?.[1]).toEqual({ memo: 'Birthday' });
    expect(updates[0]?.[1]).toEqual({ memo: 'Birthday' });
    expect(screen.queryByRole('group', { name: 'Move past allocations too?' })).toBeNull();
  });

  it('saves at once when the preview only leaves a month out, and ends the toast with the server’s words for it', async () => {
    open('card');
    const november = (await screen.findAllByRole('checkbox', { name: /^Select Bayside Aquatic Centre/ })).find((b) => b.closest('tr')?.querySelector('.st.r'));
    clickTwice((november?.closest('tr') as HTMLTableRowElement).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Bayside Aquatic Centre/ }), { target: { value: 'Living: Fuel' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[1]).toEqual({ categoryId: 'fuel', moveAllocations: false });
    expect(screen.queryByRole('group', { name: 'Move past allocations too?' })).toBeNull();
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(
      'Saved. November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.'));
  });

  it('words the toast from what the write’s answer says it applied, never from the preview or the Yes', async () => {
    // The preview offered November's move; between it and Yes the write's own plan left November out (another tab changed an
    // allocation): its answer names no month moved, so the toast says nothing moved and gives the server's words for November.
    const real = server.api;
    const leftOut = { month: '2026-11', words: 'November 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.' };
    server.api = replacing(real, (method, made) => method !== 'updateTransaction' ? undefined
      : async (...args) => ({ ...(await (made(...args) as ReturnType<BudgetApi['updateTransaction']>)), allocationMoves: { months: [], leftOut: [leftOut] } }));
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.click(within(await moves()).getByRole('button', { name: 'Yes' }));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(`Saved. ${leftOut.words}`));
    expect(document.getElementById('toast')?.textContent).not.toContain('moved');
  });

  it('opens from the keyboard too, at once', async () => {
    open();
    fireEvent.click((await grocer()).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'e' });
    expect(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('opens from any other cell too, on that cell’s box', async () => {
    open();
    clickTwice((await grocer()).cells[3] as HTMLElement);
    const payee = await screen.findByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ });
    await waitFor(() => expect(document.activeElement).toBe(payee));
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('opens a reconciled transfer with no category and a starting balance at once too', async () => {
    open();
    const transfer = (await screen.findByRole('checkbox', { name: /^Select Transfer to Bills account/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(transfer.cells[4] as HTMLElement);
    expect(await screen.findByRole('combobox', { name: /^Payee, / })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    const start = (await screen.findByRole('checkbox', { name: /^Select Starting balance/ })).closest('tr') as HTMLTableRowElement;
    clickTwice(start.cells[4] as HTMLElement);
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('saves a reconciled split’s line categories, its amounts and notes as they were', async () => {
    const api = server.api.forBudget(FIXTURE_BUDGET_ID);
    const split = (await api.getRegister('everyday', {})).transactions.find((t) => t.splits.length === 2);
    await api.reconcileAccount('everyday', { bankBalanceCents: (await api.listAccounts()).find((a) => a.id === 'everyday')?.clearedBalanceCents ?? 0, addBalancingTransaction: false });
    updates = [];
    open();
    const row = (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$257\.40/ })).closest('tr') as HTMLTableRowElement;
    expect(row.querySelector('.st.r')).toBeTruthy();
    clickTwice(row.cells[4] as HTMLElement);
    await changeCategory();
    const line2 = await screen.findByRole('combobox', { name: 'Category, line 2' });
    fireEvent.change(line2, { target: { value: 'Living: Fuel' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updates).toHaveLength(1));
    expect(updates[0]?.[0]).toBe(split?.id);
    expect(updates[0]?.[1]).toEqual({ splits: [
      { categoryId: 'groceries', amountCents: -21840 }, { categoryId: 'fuel', amountCents: -3900 },
    ] });
  });

  it('shows the server’s words in the edit row when it refuses for another reason', async () => {
    const real = server.api;
    server.api = replacing(real, (method) => method !== 'updateTransaction' ? undefined
      : () => Promise.reject(new ApiError(409, 'This transaction is reconciled. Unlock it before changing it.')));
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    await changeCategory();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.click(within(await moves()).getByRole('button', { name: 'No' }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('This transaction is reconciled. Unlock it before changing it.');
    expect(alert.closest('tr')?.classList.contains('problem')).toBe(true);
    expect(within(alert.closest('tbody') as HTMLElement).getByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeTruthy();
  });
});
