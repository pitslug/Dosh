import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import { registerViewKey } from '../../budgets/paths';

// Entering a split (owner, 2 December 2026; mockups/register.html): Split as a button pinned under the Category list, Split
// in the row menu, Enter walking down the lines, and a click on an idle split's line opening that line's box. The whole
// app against the invented server; writes are recorded.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let writes: { method: string; args: unknown[] }[] = [];
const WRITES = new Set(['createTransaction', 'updateTransaction', 'bulkTransactions', 'deleteTransaction']);
/**
 * Stands in for the server's `approvedNow` (SPEC 4.4), which the fixtures do not send yet: on the answer to a PATCH that
 * sent `approveIfReady` (sent only for a waiting row), true when the row came back no longer waiting. An answer that carries it is left as it is.
 */
function withApprovedNow(k: string, args: unknown[], answer: unknown): unknown {
  const body = args[1] as { approveIfReady?: boolean } | undefined;
  if (k !== 'updateTransaction' || !body?.approveIfReady) return answer;
  return (answer as Promise<{ needsApproval: boolean; approvedNow?: boolean | null }>).then((t) => (t.approvedNow == null ? { ...t, approvedNow: !t.needsApproval } : t));
}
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
            return (...args: unknown[]) => { writes.push({ method: k, args }); return withApprovedNow(k, args, (fn as (...a: unknown[]) => unknown).apply(t, args)); };
          },
        });
      };
    },
  });
}

let plain: Api;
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

beforeEach(() => { sessionStorage.clear(); writes = []; plain = createFixtureApi({ signedIn: true }); server.api = recording(plain); });
afterEach(() => { cleanup(); localStorage.clear(); });

const ready = () => waitFor(() => expect(document.querySelector('td[title="Living: Fuel"]')).toBeTruthy());
const key = (k: string, init: KeyboardEventInit = {}) => fireEvent.keyDown(document.activeElement ?? document.body, { key: k, ...init });
const typeHere = (value: string) => fireEvent.change(document.activeElement as HTMLElement, { target: { value } });
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const focused = () => document.activeElement as HTMLInputElement;
const name = () => focused().getAttribute('aria-label') ?? '';
const selectedAll = () => [focused().selectionStart, focused().selectionEnd].join() === [0, focused().value.length].join();
const box = (label: string | RegExp) => screen.getByRole(String(label).includes('Category') ? 'combobox' : 'textbox', { name: label }) as HTMLInputElement;
const lineBoxes = () => screen.queryAllByRole('combobox', { name: /^Category, line \d+$/ }) as HTMLInputElement[];
const rowOf = async (label: RegExp) => (await screen.findByRole('checkbox', { name: label })).closest('tr') as HTMLTableRowElement;
const listOf = (input: HTMLElement) => document.getElementById(input.getAttribute('aria-controls') ?? '') as HTMLElement;
const highlightedOption = (input: HTMLElement) => document.getElementById(input.getAttribute('aria-activedescendant') ?? '');
/** Focuses a list box and waits for its list to open, so Escape closes the list rather than cancelling the row. */
const listOpenIn = async (el: HTMLElement) => { el.focus(); await waitFor(() => expect(el.getAttribute('aria-expanded')).toBe('true')); };
const menuItems = () => within(screen.getByRole('menu')).getAllByRole('menuitem');
const menuItem = (label: string) => menuItems().find((m) => m.querySelector('span')?.textContent === label) as HTMLElement;

/** The add row with its categories arrived, the focus in its Category box with the list open. */
async function addRowCategory() {
  open();
  await ready();
  fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
  const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
  category.focus();
  await waitFor(() => expect(category.getAttribute('aria-expanded')).toBe('true'));
  await waitFor(() => expect(listOf(category).textContent).toContain('Groceries'));
  return category as HTMLInputElement;
}

describe('the Split button pinned under the Category list', () => {
  it('is the listbox\'s last option, outside the part that scrolls, and the list has no other footer', async () => {
    const category = await addRowCategory();
    const list = listOf(category);
    const options = within(list).getAllByRole('option');
    const split = options[options.length - 1] as HTMLElement;
    expect(split.getAttribute('data-label')).toBe('Split');
    expect(split.closest('.pfoot')).toBeTruthy();
    expect(split.closest('.pscroll')).toBeNull();
    expect(list.querySelector('.pscroll')?.contains(options[0] as HTMLElement)).toBe(true);
    expect(list.querySelectorAll('.pfoot [role="option"]')).toHaveLength(1);
    // Shown whatever is typed, and never the highlight for text that names no answer.
    typeHere('zzz');
    expect(within(listOf(category)).getAllByRole('option').map((o) => o.getAttribute('data-label'))).toEqual(['Split']);
    expect(category.getAttribute('aria-activedescendant')).toBeNull();
  });

  it('is reached with Down past the last answer and taken with Enter, opening the lines with the focus in line 1', async () => {
    const category = await addRowCategory();
    for (let i = 0; i < 80; i++) key('ArrowDown');
    expect(highlightedOption(category)?.getAttribute('data-label')).toBe('Split');
    expect(highlightedOption(category)?.closest('.pfoot')).toBeTruthy();
    key('Enter');
    await waitFor(() => expect(lineBoxes()).toHaveLength(2));
    expect(category.value).toBe('Split');
    await waitFor(() => expect(name()).toBe('Category, line 1'));
  });

  it('is found by typing "split", and taken with a click', async () => {
    const category = await addRowCategory();
    typeHere('spl');
    expect(highlightedOption(category)?.getAttribute('data-label')).toBe('Split');
    fireEvent.click(highlightedOption(category) as HTMLElement);
    await waitFor(() => expect(lineBoxes()).toHaveLength(2));
    expect(category.value).toBe('Split');
  });

  it('is not under the Payee list, a split line\'s list, a loan payment\'s Category list or a starting balance\'s', async () => {
    const category = await addRowCategory();
    const payee = screen.getByRole('combobox', { name: /^Payee, new transaction/ });
    payee.focus();
    await waitFor(() => expect(payee.getAttribute('aria-expanded')).toBe('true'));
    expect(listOf(payee).querySelector('.pfoot')).toBeNull();
    category.focus();
    typeHere('Split');
    const line = lineBoxes()[0] as HTMLInputElement;
    line.focus();
    await waitFor(() => expect(line.getAttribute('aria-expanded')).toBe('true'));
    expect(listOf(line).querySelector('.pfoot')).toBeNull();
    type(payee, 'Payment: Home loan');
    category.focus();
    await waitFor(() => expect(category.getAttribute('aria-expanded')).toBe('true'));
    expect(listOf(category).querySelector('.pfoot')).toBeNull();
    cleanup();

    const ids = (await plain.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.filter((t) => t.isStartingBalance).map((t) => t.id);
    for (const id of ids) await plain.forBudget(FIXTURE_BUDGET_ID).updateTransaction(id, { unlock: true });
    open();
    fireEvent.click(await screen.findByRole('button', { name: /^Edit Starting balance/ }));
    const own = await screen.findByRole('combobox', { name: /^Category, Starting balance/ });
    own.focus();
    await waitFor(() => expect(own.getAttribute('aria-expanded')).toBe('true'));
    expect(listOf(own).querySelector('.pfoot')).toBeNull();
  });
});

describe('Split in the row menu', () => {
  it('comes after Edit, with the letter S', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    expect(menuItems().map((m) => m.querySelector('span')?.textContent).slice(0, 2)).toEqual(['Edit', 'Split']);
    expect(menuItem('Split').getAttribute('aria-keyshortcuts')).toBe('S');
  });

  it('opens the row as a split: its category and whole amount on line 1, line 2 empty, the focus in line 2\'s Category with its list open', async () => {
    open();
    await ready();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    key('s');
    await waitFor(() => expect(lineBoxes()).toHaveLength(2));
    expect(box(/^Category, Coastline Fuel/).value).toBe('Split');
    expect(lineBoxes().map((l) => l.value)).toEqual(['Living: Fuel', '']);
    expect(box('Amount out, line 1').value).toBe('94.15');
    expect(box('Amount out, line 2').value).toBe('');
    await waitFor(() => expect(name()).toBe('Category, line 2'));
    expect(focused().getAttribute('aria-expanded')).toBe('true');
    expect(screen.getByText('All split')).toBeTruthy();
    expect(writes).toEqual([]);
  });

  it('is unavailable, and says why, for several ticked rows, a reconciled row, a transfer, a starting balance and a split', async () => {
    const ids = (await plain.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.filter((t) => t.isStartingBalance).map((t) => t.id);
    for (const id of ids) await plain.forBudget(FIXTURE_BUDGET_ID).updateTransaction(id, { unlock: true });
    open();
    await ready();
    const offOn = async (row: RegExp) => {
      fireEvent.contextMenu((await rowOf(row)).cells[2] as HTMLElement);
      const off = menuItem('Split').getAttribute('aria-disabled') === 'true' ? menuItem('Split').title : '';
      key('Escape');
      return off;
    };
    expect(await offOn(/^Select Harvest Lane Grocer, −\$184\.20/)).toBe('Reconciled. Unlock it first.');
    expect(await offOn(/^Select Transfer to Offset/)).toBe('A transfer cannot be split.');
    expect(await offOn(/^Select Starting balance/)).toBe('A starting balance cannot be split.');
    expect(await offOn(/^Select Harvest Lane Grocer, −\$257\.40/)).toBe('Already split. Use Edit to change its lines.');
    expect(await offOn(/^Select Coastline Fuel/)).toBe('');
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    expect(await offOn(/^Select Corner Fruit Shop/)).toBe('Split one transaction at a time');
    // Choosing it while unavailable opens nothing.
    fireEvent.contextMenu((await rowOf(/^Select Transfer to Offset/)).cells[2] as HTMLElement);
    key('s');
    expect(lineBoxes()).toHaveLength(0);
    expect(document.querySelector('tr.editing')).toBeNull();
  });
});

describe('Enter in a split', () => {
  /** Coastline Fuel ($94.15) opened from the menu as a split; the focus is in line 2's Category. */
  async function splitFuel() {
    open();
    await ready();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    key('s');
    await waitFor(() => expect(name()).toBe('Category, line 2'));
  }

  it('on the row\'s amount moves to line 1\'s Category rather than saving', async () => {
    await splitFuel();
    box(/^Amount out, Coastline Fuel/).focus();
    key('Enter');
    expect(name()).toBe('Category, line 1');
    box(/^Amount in, Coastline Fuel/).focus();
    key('Enter');
    expect(name()).toBe('Category, line 1');
    expect(writes).toEqual([]);
  });

  it('runs Category, Note, Out within a line, and from a line\'s amount to the next line\'s Category without saving', async () => {
    await splitFuel();
    await listOpenIn(box('Category, line 1'));
    key('Escape');
    key('Enter');
    expect(name()).toBe('Note, line 1');
    key('Enter');
    expect(name()).toBe('Amount out, line 1');
    typeHere('80');
    key('Enter');
    expect(name()).toBe('Category, line 2');
    expect(selectedAll()).toBe(true);
    box('Amount in, line 1').focus();
    key('Enter');
    expect(name()).toBe('Category, line 2');
    expect(writes).toEqual([]);
  });

  it('on the last line\'s amount adds a line and moves into it while the lines do not add up, and saves once they do', async () => {
    await splitFuel();
    box('Amount out, line 1').focus();
    typeHere('80');
    await listOpenIn(box('Category, line 2'));
    typeHere('Living: Groceries');
    key('Enter');
    await waitFor(() => expect(name()).toBe('Note, line 2'));
    key('Enter');
    typeHere('10');
    key('Enter');
    await waitFor(() => expect(lineBoxes()).toHaveLength(3));
    expect(name()).toBe('Category, line 3');
    expect(writes).toEqual([]);
    typeHere('Living: Household');
    key('Enter');
    await waitFor(() => expect(name()).toBe('Note, line 3'));
    key('Enter');
    typeHere('4.15');
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
    await waitFor(() => expect(lineBoxes()).toHaveLength(0));
    expect(writes[0]).toMatchObject({ method: 'updateTransaction', args: [expect.any(String), { categoryId: null,
      splits: [{ categoryId: 'fuel', amountCents: -8000 }, { categoryId: 'groceries', amountCents: -1000 }, { categoryId: 'household', amountCents: -415 }] }] });
  });

  it('saves a waiting row once its lines add up, leaving an empty last line out, and approves it', async () => {
    open();
    await ready();
    fireEvent.contextMenu((await rowOf(/^Select Evergas/)).cells[2] as HTMLElement);
    key('s');
    await waitFor(() => expect(name()).toBe('Category, line 2'));
    key('Escape');
    box('Amount out, line 2').focus();
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: null, splits: [{ categoryId: 'gas', amountCents: -17130 }], approveIfReady: true });
    expect(await screen.findByText('Saved and approved')).toBeTruthy();
  });

  it('leaves out Note when notes are hidden', async () => {
    localStorage.setItem(registerViewKey(FIXTURE_BUDGET_ID, 'everyday'), JSON.stringify({ showNote: false, showRun: true }));
    await splitFuel();
    await listOpenIn(box('Category, line 1'));
    key('Escape');
    key('Enter');
    expect(name()).toBe('Amount out, line 1');
  });

  // Each of the last line's "save" clauses is tested where only it is true: the lines do not add up and can be read.
  it('on an empty last line saves though the lines do not add up, so the refusal shows and no line is added', async () => {
    await splitFuel();
    type(box('Amount out, line 1'), '80');
    box('Amount out, line 2').focus();
    key('Enter');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.method).toBe('updateTransaction');
    expect((await screen.findByRole('alert')).textContent).toBe('The split lines add up to -$80.00 but the transaction is -$94.15.');
    expect(lineBoxes()).toHaveLength(2);
  });

  it('on the last line saves when an amount above cannot be read, so the refusal shows and no line is added', async () => {
    await splitFuel();
    type(box('Amount out, line 1'), 'abc');
    type(box('Category, line 2'), 'Living: Groceries');
    type(box('Amount out, line 2'), '10');
    box('Amount out, line 2').focus();
    key('Enter');
    expect((await screen.findByRole('alert')).textContent).toBe('Line 1: Could not read that amount.');
    expect(lineBoxes()).toHaveLength(2);
    expect(writes).toEqual([]);
  });

  it('ignores a held Enter on the last line: no line is added and nothing is saved until a fresh press', async () => {
    await splitFuel();
    type(box('Amount out, line 1'), '80');
    type(box('Category, line 2'), 'Living: Groceries');
    type(box('Amount out, line 2'), '5');
    box('Amount out, line 2').focus();
    key('Enter', { repeat: true });
    key('Enter', { repeat: true });
    expect(lineBoxes()).toHaveLength(2);
    expect(name()).toBe('Amount out, line 2');
    expect(writes).toEqual([]);
    key('Enter');
    await waitFor(() => expect(lineBoxes()).toHaveLength(3));
    expect(writes).toEqual([]);
  });

  it('on the row\'s amount in a split with no lines adds the first line and moves into it', async () => {
    open();
    await ready();
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    type(category, 'Split');
    fireEvent.click(screen.getByRole('button', { name: 'Remove line 1' }));
    fireEvent.click(screen.getByRole('button', { name: 'Remove line 1' }));
    expect(lineBoxes()).toHaveLength(0);
    const out = box(/^Amount out, new transaction/);
    type(out, '10');
    out.focus();
    key('Enter');
    await waitFor(() => expect(lineBoxes()).toHaveLength(1));
    await waitFor(() => expect(name()).toBe('Category, line 1'));
    expect(writes).toEqual([]);
  });
});

describe('choosing a category with notes hidden', () => {
  beforeEach(() => { localStorage.setItem(registerViewKey(FIXTURE_BUDGET_ID, 'everyday'), JSON.stringify({ showNote: false, showRun: true })); });

  it('moves from the row\'s Category to Out, as Enter does', async () => {
    const category = await addRowCategory();
    typeHere('Living: Groceries');
    key('Enter');
    expect(category.value).toBe('Living: Groceries');
    await waitFor(() => expect(name()).toMatch(/^Amount out, new transaction/));
  });

  it('moves from a line\'s Category to that line\'s Out', async () => {
    open();
    await ready();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    key('s');
    await waitFor(() => expect(name()).toBe('Category, line 2'));
    await waitFor(() => expect(focused().getAttribute('aria-expanded')).toBe('true'));
    typeHere('Living: Groceries');
    key('Enter');
    await waitFor(() => expect(name()).toBe('Amount out, line 2'));
  });
});

describe('a click on a line of the current split', () => {
  for (const [cell, label] of [[3, 'Category, line 2'], [4, 'Note, line 2'], [5, 'Amount out, line 2'], [6, 'Amount in, line 2']] as const) {
    it(`opens the split with line 2's box under the clicked cell focused and its text selected (cell ${cell})`, async () => {
      open();
      await ready();
      const parent = await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/);
      const line = parent.nextElementSibling?.nextElementSibling as HTMLTableRowElement;
      fireEvent.click(parent);
      fireEvent.click(line.cells[cell] as HTMLElement);
      await waitFor(() => expect(name()).toBe(label));
      expect(selectedAll()).toBe(true);
    });
  }

  it('opens on Payee from a cell with no box of its own', async () => {
    open();
    await ready();
    const parent = await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/);
    const line = parent.nextElementSibling as HTMLTableRowElement;
    fireEvent.click(parent);
    fireEvent.click(line.cells[2] as HTMLElement);
    await waitFor(() => expect(name()).toMatch(/^Payee, Harvest Lane Grocer/));
  });
});
