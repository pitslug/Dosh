import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

// The whole app against the invented server, fresh for each test. Writes are recorded with the budget they went to.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { ApiError } = await import('../../api/api');

interface Write { budgetId: string; method: string; args: unknown[] }
let writes: Write[] = [];
/** The next write is refused with this, as the server would refuse it, after being recorded. */
let refuseNext: Error | null = null;
const WRITES = new Set(['createTransaction', 'updateTransaction', 'deleteTransaction']);

function recording(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (!WRITES.has(k) || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => {
              writes.push({ budgetId, method: k, args });
              if (refuseNext) { const e = refuseNext; refuseNext = null; return Promise.reject(e); }
              return (fn as (...a: unknown[]) => unknown).apply(t, args);
            };
          },
        });
      };
    },
  });
}

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); writes = []; refuseNext = null; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const box = (name: string | RegExp) => screen.getByRole('textbox', { name });
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const enter = (el: HTMLElement) => fireEvent.keyDown(el, { key: 'Enter' });
// Enter moves to the next box and saves only from Out or In (or a split's last box); Ctrl+Enter saves from any box.
const ctrlEnter = (el: HTMLElement) => fireEvent.keyDown(el, { key: 'Enter', ctrlKey: true });
/** Every answer the box's list offers (its labels, in order), opening the list if it is closed. */
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...new Set([...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? ''))];
};
const lineBoxes = () => screen.queryAllByRole('combobox', { name: /^Category, line \d+$/ });
const savedWrites = () => writes.filter((w) => w.method !== 'deleteTransaction');
const at = <T,>(xs: readonly T[], i: number): T => { const v = xs[i]; if (v === undefined) throw new Error(`nothing at ${i}`); return v; };
/** A register row found by its select box. A click makes it current; a click on the current row opens it. */
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLElement;
const clickTwice = async (name: RegExp) => { const row = await rowOf(name); fireEvent.click(row); fireEvent.click(row); };

async function startAdding() {
  open();
  fireEvent.click(await screen.findByRole('button', { name: 'Add transaction' }));
  const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
  const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
  // The categories arrive from the server after the row opens.
  await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
  return { payee, category, out: box(/^Amount out, new transaction/), inn: box(/^Amount in, new transaction/) };
}

/** Opens the seeded split (Harvest Lane Grocer, 5 Dec: Groceries $218.40 and Household $39.00) for editing. */
async function editSeededSplit() {
  open();
  await clickTwice(/^Select Harvest Lane Grocer, −\$257\.40/);
  return { category: await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), out: box(/^Amount out, Harvest Lane Grocer/) };
}

describe('making a split in the add row', () => {
  it('opens two lines when Split is typed, the first taking the category the row had', async () => {
    const { category } = await startAdding();
    expect(lineBoxes()).toHaveLength(0);
    type(category, 'Living: Groceries');
    type(category, 'Spli');
    type(category, 'Split');
    const lines = lineBoxes();
    expect(lines).toHaveLength(2);
    expect((at(lines, 0) as HTMLInputElement).value).toBe('Living: Groceries');
    expect((at(lines, 1) as HTMLInputElement).value).toBe('');
    expect((category as HTMLInputElement).value).toBe('Split');
    expect(screen.getByRole('textbox', { name: 'Amount out, line 1' })).toBeTruthy();
    expect(screen.getByRole('textbox', { name: 'Amount in, line 2' })).toBeTruthy();
    expect(screen.getByRole('textbox', { name: 'Note, line 2' })).toBeTruthy();
  });

  it('offers Split after the categories, and a line only leaf categories', async () => {
    const { category } = await startAdding();
    const offered = listOf(category);
    expect(offered.indexOf('Split')).toBe(offered.length - 1);
    type(category, 'Split');
    const lineList = listOf(at(lineBoxes(), 0));
    expect(lineList).toContain('Living: Groceries');
    expect(lineList).not.toContain('Unallocated');
    expect(lineList).not.toContain('Split');
    expect(lineList.some((o) => o.startsWith('Transfer'))).toBe(false);
  });

  it('adds a line with Add line, putting the focus in its Category box, and takes one away with Remove', async () => {
    const { category } = await startAdding();
    type(category, 'Split');
    fireEvent.click(screen.getByRole('button', { name: 'Add line' }));
    expect(lineBoxes()).toHaveLength(3);
    expect(document.activeElement).toBe(at(lineBoxes(), 2));
    type(at(lineBoxes(), 1), 'Living: Fuel');
    fireEvent.click(screen.getByRole('button', { name: 'Remove line 1' }));
    expect(lineBoxes()).toHaveLength(2);
    expect((at(lineBoxes(), 0) as HTMLInputElement).value).toBe('Living: Fuel');
    expect(document.activeElement).toBe(at(lineBoxes(), 0));
    expect(screen.queryByRole('button', { name: 'Remove line 3' })).toBeNull();
  });

  it('moves Save, Cancel and the alert to the closing row, so Tab runs row, lines, Add line, Save', async () => {
    const { category } = await startAdding();
    type(category, 'Split');
    const rows = [...document.querySelectorAll('tbody tr.editing')];
    expect(rows).toHaveLength(4);
    expect(within(rows[0] as HTMLElement).queryByRole('button', { name: 'Save' })).toBeNull();
    const closing = rows[3] as HTMLElement;
    const order = within(closing).getAllByRole('button').map((b) => b.textContent);
    expect(order).toEqual(['Add line', 'Save', 'Cancel']);
  });

  it('shows what is left to split as the amounts are typed', async () => {
    const { category, out } = await startAdding();
    type(category, 'Split');
    type(out, '30');
    expect(screen.getByText('Left to split $30.00')).toBeTruthy();
    type(screen.getByRole('textbox', { name: 'Amount out, line 1' }), '17.60');
    expect(screen.getByText('Left to split $12.40')).toBeTruthy();
    type(screen.getByRole('textbox', { name: 'Amount out, line 2' }), '12.40');
    expect(screen.getByText('All split')).toBeTruthy();
    type(screen.getByRole('textbox', { name: 'Amount out, line 2' }), '15.40');
    expect(screen.getByText('$3.00 over the total')).toBeTruthy();
    type(screen.getByRole('textbox', { name: 'Amount out, line 2' }), '+5');
    expect(screen.getByText('Check the amounts')).toBeTruthy();
  });

  it('saves the whole split with Ctrl+Enter from a line, as lines in the order shown, to the budget on screen', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Market Hall');
    type(category, 'Split');
    type(out, '30');
    type(at(lineBoxes(), 0), 'Living: Groceries');
    type(screen.getByRole('textbox', { name: 'Amount out, line 1' }), '20');
    type(at(lineBoxes(), 1), 'Living: Household');
    type(screen.getByRole('textbox', { name: 'Note, line 2' }), 'bin bags');
    const last = screen.getByRole('textbox', { name: 'Amount out, line 2' });
    type(last, '10');
    ctrlEnter(last);
    await waitFor(() => expect(lineBoxes()).toHaveLength(0));
    expect(savedWrites()).toEqual([{
      budgetId: FIXTURE_BUDGET_ID, method: 'createTransaction',
      args: [{ accountId: 'everyday', date: expect.any(String), amountCents: -3000, payeeName: 'Market Hall',
        splits: [{ categoryId: 'groceries', amountCents: -2000 }, { categoryId: 'household', amountCents: -1000, memo: 'bin bags' }] }],
    }]);
    const parent = (await screen.findByText('Market Hall')).closest('tr') as HTMLElement;
    expect(parent.textContent).toContain('Split');
    const lines = [parent.nextElementSibling, parent.nextElementSibling?.nextElementSibling].map((r) => r?.textContent ?? '');
    expect(at(lines, 0)).toContain('Living: Groceries');
    expect(at(lines, 0)).toContain('$20.00');
    expect(at(lines, 1)).toContain('Living: Household');
    expect(at(lines, 1)).toContain('bin bags');
  });

  it('adds a line and does not save when Enter is pressed on Add line', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Market Hall');
    type(category, 'Split');
    type(out, '30');
    const add = screen.getByRole('button', { name: 'Add line' });
    // A browser turns Enter on a button into a click; the row's Enter-saves handler must leave it alone.
    act(() => { enter(add); fireEvent.click(add); });
    expect(lineBoxes()).toHaveLength(3);
    expect(savedWrites()).toEqual([]);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('refuses before the round trip a line with an amount and no category', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Market Hall');
    type(category, 'Split');
    type(out, '30');
    type(at(lineBoxes(), 0), 'Living: Groceries');
    type(screen.getByRole('textbox', { name: 'Amount out, line 1' }), '20');
    const second = screen.getByRole('textbox', { name: 'Amount out, line 2' });
    type(second, '10');
    ctrlEnter(second);
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('Choose a category for line 2.');
    expect(savedWrites()).toEqual([]);
    // The refusal is tied to line 2's box, and to no other.
    expect(at(lineBoxes(), 1).getAttribute('aria-invalid')).toBe('true');
    expect(at(lineBoxes(), 1).getAttribute('aria-describedby')).toBe(alert.id);
    expect(at(lineBoxes(), 0).getAttribute('aria-invalid')).toBeNull();
    expect(screen.getByRole('combobox', { name: /^Category, new transaction/ }).getAttribute('aria-invalid')).toBeNull();
  });

  it('shows the server\'s refusal of lines that do not add up in the row, which stays open as typed', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Market Hall');
    type(category, 'Split');
    type(out, '30');
    type(at(lineBoxes(), 0), 'Living: Groceries');
    const amount = screen.getByRole('textbox', { name: 'Amount out, line 1' });
    type(amount, '20');
    ctrlEnter(amount);
    expect((await screen.findByRole('alert')).textContent).toBe('The split lines add up to -$20.00 but the transaction is -$30.00.');
    expect(savedWrites()).toHaveLength(1);
    expect((at(lineBoxes(), 0) as HTMLInputElement).value).toBe('Living: Groceries');
    expect((screen.getByRole('textbox', { name: 'Amount out, line 1' }) as HTMLInputElement).value).toBe('20');
    expect((screen.getByRole('combobox', { name: /^Category, new transaction/ }) as HTMLInputElement).value).toBe('Split');
  });

  it('does not fill in a remembered payee\'s category on a split', async () => {
    const { payee, category } = await startAdding();
    type(category, 'Split');
    type(payee, 'Corner Fruit Shop');
    expect((category as HTMLInputElement).value).toBe('Split');
    expect(lineBoxes().map((l) => (l as HTMLInputElement).value)).toEqual(['', '']);
  });
});

describe('editing a split', () => {
  it('opens with Split in the Category box and the stored lines beneath', async () => {
    const { category } = await editSeededSplit();
    expect((category as HTMLInputElement).value).toBe('Split');
    expect(lineBoxes().map((l) => (l as HTMLInputElement).value)).toEqual(['Living: Groceries', 'Living: Household']);
    expect((screen.getByRole('textbox', { name: 'Amount out, line 1' }) as HTMLInputElement).value).toBe('218.40');
    expect(screen.getByText('All split')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Delete' })).toBeTruthy();
  });

  it('hides the lines when the box leaves Split, brings them back if Split is typed again, and sends an empty list of lines', async () => {
    const { category } = await editSeededSplit();
    type(category, 'Living: Groceries');
    expect(lineBoxes()).toHaveLength(0);
    type(category, 'Split');
    expect(lineBoxes().map((l) => (l as HTMLInputElement).value)).toEqual(['Living: Groceries', 'Living: Household']);
    type(category, 'Living: Groceries');
    // Enter in the box's open list chooses the answer; Save saves.
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(savedWrites()).toHaveLength(1));
    expect(at(savedWrites(), 0)).toMatchObject({ budgetId: FIXTURE_BUDGET_ID, method: 'updateTransaction', args: [expect.any(String), { splits: [], categoryId: 'groceries' }] });
    await waitFor(() => expect(screen.queryByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeNull());
  });

  it('sends only the changed date, payee or note of a split, so its lines are kept', async () => {
    await editSeededSplit();
    const note = box(/^Note, Harvest Lane Grocer/);
    type(note, 'weekly shop');
    ctrlEnter(note);
    await waitFor(() => expect(savedWrites()).toHaveLength(1));
    expect(at(savedWrites(), 0).args[1]).toEqual({ memo: 'weekly shop' });
  });

  it('is not offered on a starting balance', async () => {
    open();
    const edits = await screen.findAllByRole('button', { name: /^Edit Starting balance/ });
    fireEvent.click(at(edits, 0));
    fireEvent.click(await screen.findByRole('button', { name: 'Unlock and edit' }));
    const category = await screen.findByRole('combobox', { name: /^Category, Starting balance|^Category, transaction/ });
    expect(listOf(category)).not.toContain('Split');
    expect(listOf(category)).toContain('Living: Groceries');
  });
});

describe('a split in the list', () => {
  it('shows Split and the running total on the parent, and each line beneath with no box or tick of its own', async () => {
    open();
    const parent = await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/);
    expect(within(parent).getByText('Split')).toBeTruthy();
    const lines = [parent.nextElementSibling, parent.nextElementSibling?.nextElementSibling] as HTMLElement[];
    expect(lines.map((l) => l.className)).toEqual(['split', 'split']);
    expect(at(lines, 0).textContent).toContain('Living: Groceries');
    expect(at(lines, 0).textContent).toContain('$218.40');
    expect(at(lines, 1).textContent).toContain('$39.00');
    for (const l of lines) {
      expect(within(l).queryByRole('checkbox')).toBeNull();
      expect(within(l).queryByRole('button')).toBeNull();
    }
    // Clicking a line acts on its parent.
    fireEvent.click(at(lines, 1));
    expect(parent.className).toContain('cur');
    fireEvent.click(within(parent).getByRole('checkbox'));
    expect((await screen.findByRole('toolbar', { name: /selected/i })).textContent).toContain('1 selected');
  });
});

describe('a category whose name is a word the Category box keeps for itself', () => {
  it('cannot take a split\'s lines away: Split still means Split, and the category is shown in full', async () => {
    const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    await server.api.forBudget(FIXTURE_BUDGET_ID).createCategory({ groupId: 'living', name: 'Split' });
    await server.api.forBudget(FIXTURE_BUDGET_ID).createCategory({ groupId: 'living', name: 'unallocated' });
    const { category } = await editSeededSplit();
    await waitFor(() => expect(listOf(category)).toContain('Living: Split'));
    expect(listOf(category).filter((o) => o.toLowerCase() === 'split')).toEqual(['Split']);
    expect(listOf(category)).toContain('Living: unallocated');
    expect(listOf(at(lineBoxes(), 0))).toContain('Living: Split');
    expect((category as HTMLInputElement).value).toBe('Split');
    expect(lineBoxes().map((l) => (l as HTMLInputElement).value)).toEqual(['Living: Groceries', 'Living: Household']);
    const note = box(/^Note, Harvest Lane Grocer/);
    type(note, 'weekly shop');
    ctrlEnter(note);
    await waitFor(() => expect(savedWrites()).toHaveLength(1));
    expect(at(savedWrites(), 0).args[1]).toEqual({ memo: 'weekly shop' });
    expect(errors.mock.calls.some((c) => String(c[0]).includes('same key'))).toBe(false);
    errors.mockRestore();
  });
});

describe('a split line on a hidden category', () => {
  it('opens showing the category, marked hidden, and an edit of the note alone saves without touching the lines', async () => {
    await server.api.forBudget(FIXTURE_BUDGET_ID).updateCategory('household', { isHidden: true });
    await editSeededSplit();
    await waitFor(() => expect(lineBoxes().map((l) => (l as HTMLInputElement).value)).toEqual(['Living: Groceries', 'Living: Household (hidden)']));
    expect(listOf(at(lineBoxes(), 1))).toContain('Living: Household (hidden)');
    const note = box(/^Note, Harvest Lane Grocer/);
    type(note, 'weekly shop');
    ctrlEnter(note);
    await waitFor(() => expect(savedWrites()).toHaveLength(1));
    expect(at(savedWrites(), 0).args[1]).toEqual({ memo: 'weekly shop' });
  });
});

describe('the row\'s buttons and alert with the running total hidden', () => {
  it('are always in a row the no-run rule leaves alone (tr.editing)', async () => {
    // jsdom does not lay out, so the rule and the markup it keys on are checked separately.
    // Read from disk: the test run turns imported CSS into nothing. Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const css = fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');
    expect(css).toContain('.reg table.no-run tr:not(.editing) td:nth-child(8)');
    expect(css).not.toMatch(/table\.no-run td:nth-child\(8\)/);
    const inEditingRow = (el: HTMLElement) => expect(el.closest('tr')?.classList.contains('editing'), el.textContent ?? '').toBe(true);

    const { category } = await startAdding();
    for (const name of ['Save', 'Cancel']) inEditingRow(screen.getByRole('button', { name }));
    type(category, 'Split');
    for (const name of ['Save', 'Cancel', 'Add line', 'Remove line 1', 'Remove line 2']) inEditingRow(screen.getByRole('button', { name }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    inEditingRow(await screen.findByRole('alert'));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    await clickTwice(/^Select Corner Fruit Shop/);
    for (const name of ['Save', 'Cancel', 'Delete']) inEditingRow(await screen.findByRole('button', { name }));
  });
});

describe('a refusal from the server on a row that is not a split', () => {
  const refuse = (status: number, words: string) => { refuseNext = new ApiError(status, words); };

  it('shows in the add row in the server\'s words, keeps the row as typed, and clears when the row is edited', async () => {
    const { payee, category, out } = await startAdding();
    type(payee, 'Market Hall');
    type(category, 'Living: Groceries');
    type(out, '12');
    refuse(409, 'Everyday is closed. Reopen it to add transactions.');
    enter(out);
    expect((await screen.findByRole('alert')).textContent).toBe('Everyday is closed. Reopen it to add transactions.');
    expect((payee as HTMLInputElement).value).toBe('Market Hall');
    expect((out as HTMLInputElement).value).toBe('12');
    type(out, '13');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('shows in an edit row, and is gone when the row is cancelled and opened again', async () => {
    open();
    await clickTwice(/^Select Corner Fruit Shop/);
    const out = await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ });
    type(out, '40');
    refuse(409, 'This transaction is cleared, so it needs a category. Un-clear it before removing its category.');
    enter(out);
    expect((await screen.findByRole('alert')).textContent).toBe('This transaction is cleared, so it needs a category. Un-clear it before removing its category.');
    expect((out as HTMLInputElement).value).toBe('40');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    // A cancelled row stays the current row, so one click opens it again.
    fireEvent.click(await rowOf(/^Select Corner Fruit Shop/));
    await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ });
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('shows on a transfer, and clears when the row is edited', async () => {
    const { payee, out } = await startAdding();
    type(payee, 'Transfer: Offset');
    type(out, '50');
    refuse(409, 'Offset is closed. Reopen it to transfer to it.');
    enter(out);
    expect((await screen.findByRole('alert')).textContent).toBe('Offset is closed. Reopen it to transfer to it.');
    expect(at(savedWrites(), 0).args[0]).toMatchObject({ transferAccountId: 'offset', amountCents: -5000 });
    expect((payee as HTMLInputElement).value).toBe('Transfer: Offset');
    type(box(/^Note, new transaction/), 'top up');
    expect(screen.queryByRole('alert')).toBeNull();
  });
});
