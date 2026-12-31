import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Api, BudgetApi } from '../../api/api';
import type { CreateTransactionRequest } from '../../api/types';
import { recording, replacing } from '../../testApi';
import { answersOf, chooseFrom, listOfBox } from '../../testLists';

// The add and edit row's own line of buttons and its state circle (owner, 1 January 2027; mockups/register.html): a new row
// can be saved cleared, and Save & Add saves it and opens another on the same date.
const server = vi.hoisted(() => ({ api: undefined as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');
const { ApiError } = await import('../../api');

const WRITES: ReadonlySet<keyof BudgetApi> = new Set(['createTransaction', 'updateTransaction'] as const);
let writes: { method: keyof BudgetApi; args: unknown[] }[] = [];
beforeEach(() => { sessionStorage.clear(); writes = []; server.api = recording(createFixtureApi({ signedIn: true }), WRITES, (w) => writes.push(w)); });
afterEach(() => { cleanup(); localStorage.clear(); });

const open = async (account = 'everyday') => {
  openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`);
  await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ });
};
const add = async () => {
  await waitFor(() => { fireEvent.click(screen.getByRole('button', { name: /Add transaction/ })); expect(payee()).toBeTruthy(); });
};
const boxNamed = (role: 'combobox' | 'textbox', start: string) => screen.getByRole<HTMLInputElement>(role, { name: new RegExp(`^${start}, new transaction`) });
const payee = () => boxNamed('combobox', 'Payee');
const date = () => boxNamed('combobox', 'Date');
const out = () => boxNamed('textbox', 'Amount out');
const circle = () => screen.getByRole('button', { name: 'Cleared, new transaction' });
const button = (name: string) => screen.getByRole('button', { name });
const type = (box: HTMLElement, value: string) => fireEvent.change(box, { target: { value } });
const sent = (i: number) => writes[i]?.args[0] as CreateTransactionRequest;

/** Fills in the new row: a payee new to the budget, groceries, an amount. */
const fill = async (name: string, amount: string) => {
  type(payee(), name);
  await chooseFrom(boxNamed('combobox', 'Category'), 'Living: Groceries');
  type(out(), amount);
};
/** The next row, once the one before is saved: the same boxes, empty. */
const nextRow = () => waitFor(() => { expect(out().value).toBe(''); expect(payee().value).toBe(''); });

describe('the buttons of the add and edit row', () => {
  it('have a line of their own beneath the row, any refusal between them', async () => {
    await open();
    await add();
    const acts = button('Save').closest('tr') as HTMLTableRowElement;
    expect([...acts.querySelectorAll('button')].map((b) => b.textContent)).toEqual(['Save', 'Save & Add', 'Cancel']);
    expect(acts.previousElementSibling).toBe(payee().closest('tr'));
    fireEvent.click(button('Save'));
    const refusal = (await screen.findByRole('alert')).closest('tr') as HTMLTableRowElement;
    expect(refusal.previousElementSibling).toBe(payee().closest('tr'));
    expect(refusal.nextElementSibling).toBe(button('Save').closest('tr'));
  });

  it('on a stored row are Save and Cancel, its circle a picture of its state', async () => {
    await open();
    const row = screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }).closest('tr') as HTMLElement;
    fireEvent.click(row); fireEvent.click(row);
    const acts = (await screen.findByRole('button', { name: 'Save' })).closest('tr') as HTMLElement;
    expect([...acts.querySelectorAll('button')].map((b) => b.textContent)).toEqual(['Save', 'Cancel']);
    expect(within(acts.previousElementSibling as HTMLElement).getByRole('img', { name: 'Cleared' })).toBeTruthy();
  });

  it('are brought into view when a row at the foot of the list opens', async () => {
    const seen: Element[] = [];
    const before = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = function (this: Element) { seen.push(this); };
    try {
      await open();
      const row = screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }).closest('tr') as HTMLElement;
      fireEvent.click(row); fireEvent.click(row);
      const acts = (await screen.findByRole('button', { name: 'Save' })).closest('tr');
      expect(seen).toContain(acts);
    } finally { Element.prototype.scrollIntoView = before; }
  });

  it('sit beneath a split’s lines', async () => {
    await open();
    await add();
    await chooseFrom(boxNamed('combobox', 'Category'), 'Split');
    const addLine = await screen.findByRole('button', { name: 'Add line' });
    expect(button('Save').closest('tr')?.previousElementSibling).toBe(addLine.closest('tr'));
  });
});

describe('the circle on a new row', () => {
  it('pressed, the row is saved cleared', async () => {
    await open();
    await add();
    await fill('Fig and Olive', '12.50');
    expect(circle().getAttribute('aria-pressed')).toBe('false');
    fireEvent.click(circle());
    expect(circle().getAttribute('aria-pressed')).toBe('true');
    fireEvent.click(button('Save'));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(sent(0)).toMatchObject({ payeeName: 'Fig and Olive', amountCents: -1250, cleared: true });
    const row = (await screen.findByRole('checkbox', { name: /^Select Fig and Olive/ })).closest('tr') as HTMLElement;
    expect(within(row).getByRole('button', { name: 'Cleared. Fig and Olive' })).toBeTruthy();
  });

  it('left alone, or pressed twice, the row is saved not cleared', async () => {
    await open();
    await add();
    await fill('Fig and Olive', '12.50');
    fireEvent.click(circle()); fireEvent.click(circle());
    fireEvent.click(button('Save'));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(sent(0).cleared).toBeUndefined();
  });

  it('is one press when double-clicked, as a stored row’s is', async () => {
    await open();
    await add();
    fireEvent.click(circle(), { detail: 1 }); fireEvent.click(circle(), { detail: 2 });
    expect(circle().getAttribute('aria-pressed')).toBe('true');
  });

  it('is not pressed again and again by a held key', async () => {
    await open();
    await add();
    expect(fireEvent.keyDown(circle(), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(circle(), { key: ' ', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(circle(), { key: 'Enter' })).toBe(true);
  });
});

describe('Save & Add', () => {
  it('saves the row and opens an empty one on the same date, ready for its payee', async () => {
    await open();
    await add();
    await fill('Fig and Olive', '12.50');
    type(date(), '08/12/2026');
    fireEvent.click(circle());
    fireEvent.click(button('Save & Add'));
    await nextRow();
    expect(writes).toHaveLength(1);
    expect(sent(0)).toMatchObject({ date: '2026-12-08', cleared: true });
    expect(date().value).toBe('08/12/2026');
    expect(circle().getAttribute('aria-pressed')).toBe('false');
    await waitFor(() => expect(document.activeElement).toBe(payee()));
    // And again, from the row it opened.
    await fill('Plum Street', '3');
    fireEvent.click(button('Save & Add'));
    await waitFor(() => expect(writes).toHaveLength(2));
    expect(sent(1)).toMatchObject({ payeeName: 'Plum Street', date: '2026-12-08' });
    expect(sent(1).cleared).toBeUndefined();
    await nextRow();
    expect(date().value).toBe('08/12/2026');
  });

  it('keeps the row, and opens no other, when it is refused', async () => {
    await open();
    await add();
    type(payee(), 'Fig and Olive');
    fireEvent.click(button('Save & Add'));
    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(payee().value).toBe('Fig and Olive');
    expect(writes).toHaveLength(0);
  });

  it('is one press when double-clicked: the second never reaches the row it opened', async () => {
    await open();
    await add();
    fireEvent.click(button('Save & Add'), { detail: 2 });
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('after Cancel, a row added later is dated today', async () => {
    await open();
    await add();
    await fill('Fig and Olive', '12.50');
    type(date(), '08/12/2026');
    fireEvent.click(button('Save & Add'));
    await nextRow();
    fireEvent.click(button('Cancel'));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Save' })).toBeNull());
    await add();
    expect(date().value).toBe('10/12/2026');
  });

  it('Enter still held from the press chooses nothing in the list the next row opens on', async () => {
    await open();
    await add();
    await waitFor(() => expect(answersOf(payee()).length).toBeGreaterThan(3));
    fireEvent.keyDown(payee(), { key: 'ArrowDown' });
    expect(fireEvent.keyDown(payee(), { key: 'Enter', repeat: true })).toBe(false);
    expect(payee().value).toBe('');
    expect(listOfBox(payee())).not.toBeNull();
  });

  it('after a duplicate opens an empty row, not another copy', async () => {
    await open();
    const box = screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ });
    act(() => box.focus());
    fireEvent.keyDown(box, { key: 'd' });
    await waitFor(() => expect(payee().value).toBe('Coastline Fuel'));
    await waitFor(() => expect(boxNamed('combobox', 'Category').value).toBe('Living: Fuel'));
    fireEvent.click(button('Save & Add'));
    await nextRow();
    expect(boxNamed('combobox', 'Category').value).toBe('');
  });

  it('on All accounts keeps the account too', async () => {
    await open('all');
    await add();
    await chooseFrom(boxNamed('combobox', 'Account'), 'Bills account');
    await fill('Fig and Olive', '12.50');
    type(date(), '08/12/2026');
    fireEvent.click(button('Save & Add'));
    await nextRow();
    expect(sent(0)).toMatchObject({ accountId: 'bills', date: '2026-12-08' });
    expect(boxNamed('combobox', 'Account').value).toBe('Bills account');
    expect(date().value).toBe('08/12/2026');
    await waitFor(() => expect(document.activeElement).toBe(payee()));
  });
});

describe('a save still on its way', () => {
  /** Whether the held call has been asked. */
  let reached = false;
  /** Holds the answers of one call (a new transaction's, unless named) until released; what they then give is the server's own. */
  function holdSave(call: keyof BudgetApi = 'createTransaction') {
    let release = () => {};
    reached = false;
    const gate = new Promise<void>((r) => { release = r; });
    const inner = server.api;
    server.api = replacing(inner, (method, real) => (method !== call ? undefined : async (...args) => {
      const answer = await (real(...args) as Promise<unknown>).then((given) => () => given, (e: unknown) => () => { throw e; });
      reached = true;
      await gate;
      return answer();
    }));
    return () => release();
  }
  const landed = async (payeeName: string) => { await screen.findByRole('checkbox', { name: new RegExp(`^Select ${payeeName}`) }); await screen.findByText('Saved'); };
  const closed = () => waitFor(() => expect(screen.queryByRole('button', { name: 'Save' })).toBeNull());
  /** A new row on 8 December, sent with Save & Add and then cancelled before its answer. */
  const sendThenCancel = async () => {
    await fill('Fig and Olive', '12.50');
    type(date(), '08/12/2026');
    fireEvent.click(button('Save & Add'));
    await waitFor(() => expect(writes).toHaveLength(1));
    fireEvent.click(button('Cancel'));
    await closed();
  };

  it('opens nothing once its row is cancelled, and the row added later is dated today', async () => {
    const release = holdSave();
    try {
      await open(); await add(); await sendThenCancel();
      release();
      await landed('Fig and Olive');
      expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
      await add();
      expect(date().value).toBe('10/12/2026');
    } finally { release(); }
  });

  it.each(['Save', 'Save & Add'])('sent with %s, leaves what is typed in the row opened after it alone', async (press) => {
    const release = holdSave();
    try {
      await open(); await add();
      await fill('Fig and Olive', '12.50');
      fireEvent.click(button(press));
      await waitFor(() => expect(writes).toHaveLength(1));
      fireEvent.click(button('Cancel'));
      await closed();
      await add();
      type(payee(), 'Plum Street'); type(out(), '99');
      release();
      await landed('Fig and Olive');
      expect([payee().value, out().value]).toEqual(['Plum Street', '99']);
    } finally { release(); }
  });

  it('on All accounts, never gives its account to a duplicate opened after it', async () => {
    const release = holdSave();
    try {
      openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/all`);
      const tick = await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ });
      await add();
      await chooseFrom(boxNamed('combobox', 'Account'), 'Bills account');
      await sendThenCancel();
      fireEvent.click(tick.closest('tr') as HTMLElement);
      fireEvent.keyDown(document.body, { key: 'd' });
      await waitFor(() => expect(payee().value).toBe('Coastline Fuel'));
      release();
      await landed('Fig and Olive');
      expect(boxNamed('combobox', 'Account').value).toBe('Everyday');
      expect(payee().value).toBe('Coastline Fuel');
    } finally { release(); }
  });

  it('says so, and takes no typing the next row would lose', async () => {
    const release = holdSave();
    try {
      await open(); await add();
      await fill('Fig and Olive', '12.50');
      fireEvent.click(button('Save & Add'));
      expect(await screen.findByText('Saving…')).toBeTruthy();
      type(payee(), 'Plum Street'); type(out(), '99');
      fireEvent.click(circle());
      expect([payee().value, out().value, circle().getAttribute('aria-pressed')]).toEqual(['Fig and Olive', '12.50', 'false']);
      release();
      await nextRow();
      expect(screen.queryByText('Saving…')).toBeNull();
      type(payee(), 'Plum Street');
      expect(payee().value).toBe('Plum Street');
    } finally { release(); }
  });

  /** Opens a stored row for editing and types an amount in its Out box. */
  const editOut = async (name: RegExp, amount: string) => {
    const row = (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLTableRowElement;
    fireEvent.click(row); fireEvent.click(row);
    type(await screen.findByRole('textbox', { name: /^Amount out, / }), amount);
  };
  const saveSoon = async () => { fireEvent.click(button('Save')); await waitFor(() => expect(reached).toBe(true)); };
  /** The register has settled after the held answer landed: a later read of its own has come and gone. */
  const settled = () => act(async () => { for (let i = 0; i < 20; i++) await Promise.resolve(); });

  it.each([['reconciled', /^Select Harvest Lane Grocer, −\$184\.20/], ['ordinary', /^Select Coastline Fuel/]])(
    'on %s row cancelled while the server is judging the edit, asks nothing and sends nothing', async (_, name) => {
      const release = holdSave('previewTransactionMoves');
      try {
        await open();
        await editOut(name, '190.00');
        await saveSoon();
        fireEvent.click(button('Cancel'));
        await closed();
        release();
        await settled();
        expect(screen.queryByRole('alertdialog')).toBeNull();
        // Another row's edit, saved after it, is the first and only write.
        await editOut(/^Select Corner Fruit Shop/, '35.00');
        fireEvent.click(button('Save'));
        await waitFor(() => expect(writes.length).toBeGreaterThan(0));
        expect(writes.map((w) => (w.args[1] as { amountCents?: number }).amountCents)).toEqual([-3500]);
      } finally { release(); }
    });

  it('of an edit, leaves the row opened after it open', async () => {
    const release = holdSave('updateTransaction');
    try {
      await open();
      await editOut(/^Select Coastline Fuel/, '95.00');
      await saveSoon();
      fireEvent.click(button('Cancel'));
      await closed();
      await editOut(/^Select Corner Fruit Shop/, '35.00');
      release();
      await screen.findByText('Saved');
      expect(screen.getByRole<HTMLInputElement>('textbox', { name: /^Amount out, Corner Fruit Shop/ }).value).toBe('35.00');
    } finally { release(); }
  });

  it('leaves its calendar, its split lines and the focus as they were, and a held Ctrl+Enter sends it once', async () => {
    const release = holdSave();
    try {
      await open(); await add();
      type(payee(), 'Fig and Olive');
      await chooseFrom(boxNamed('combobox', 'Category'), 'Split');
      type(out(), '12.50');
      const removes = () => screen.getAllByRole('button', { name: /^Remove/ });
      await waitFor(() => expect(removes().length).toBeGreaterThan(0));
      await chooseFrom(screen.getByRole('combobox', { name: 'Category, line 1' }), 'Living: Groceries');
      type(screen.getByRole('textbox', { name: 'Amount out, line 1' }), '12.50');
      const drawn = removes().length;
      act(() => date().focus());
      const day = () => date().getAttribute('aria-activedescendant');
      const was = day();
      expect(was).not.toBeNull();
      expect(fireEvent.keyDown(date(), { key: 'Enter', ctrlKey: true })).toBe(false);
      await waitFor(() => expect(reached).toBe(true));
      fireEvent.keyDown(date(), { key: 'ArrowRight' });
      expect(day()).toBe(was);
      fireEvent.click(removes()[0] as HTMLElement);
      fireEvent.click(button('Add line'));
      expect(removes()).toHaveLength(drawn);
      expect(document.activeElement).toBe(date());
    } finally { release(); }
    await landed('Fig and Olive');
    expect(writes).toHaveLength(1);
  });

  it('with Ctrl+Enter still held, a refused row is not sent again and again', async () => {
    server.api = replacing(server.api, (method) => (method !== 'createTransaction' ? undefined : (...args) => {
      writes.push({ method, args });
      return Promise.reject(new ApiError(409, 'Refused for the test'));
    }));
    await open(); await add();
    await fill('Fig and Olive', '12.50');
    fireEvent.keyDown(out(), { key: 'Enter', ctrlKey: true });
    await screen.findByText('Refused for the test');
    expect(fireEvent.keyDown(out(), { key: 'Enter', ctrlKey: true, repeat: true })).toBe(false);
    await settled();
    expect(writes).toHaveLength(1);
  });

  it('that is then refused gives the row back as it was sent: what was typed meanwhile is in no box and no list', async () => {
    const refusal = new Error('Refused for the test');
    const inner = server.api;
    let refuse = () => {};
    const gate = new Promise<void>((_, no) => { refuse = () => no(refusal); });
    server.api = replacing(inner, (method) => (method !== 'createTransaction' ? undefined : () => gate));
    await open(); await add();
    await fill('Fig and Olive', '12.50');
    fireEvent.focus(payee());
    fireEvent.click(button('Save'));
    await screen.findByText('Saving…');
    try {
      type(payee(), 'Coastline');
      expect(listOfBox(payee())?.querySelector('[data-label="Coastline Fuel"]') ?? null).toBeNull();
      expect(payee().readOnly && date().readOnly && out().readOnly).toBe(true);
    } finally { refuse(); }
    await waitFor(() => expect(screen.queryByText('Saving…')).toBeNull());
    fireEvent.keyDown(payee(), { key: 'Tab' });
    expect([payee().value, out().value, payee().readOnly]).toEqual(['Fig and Olive', '12.50', false]);
  });
});
