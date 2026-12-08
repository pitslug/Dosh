import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import { numericDate, toIso } from '../../dates';
import { today } from '../../clock';

// The register's row menu (owner, 1 December 2026; mockups/register.html): right-click a row, or the Menu key or Shift+F10
// on the current row. Edit, Approve, Mark cleared or not cleared, Duplicate and Delete, through the existing writes and
// undo. Delete asks once, in the bar above the list; Duplicate opens an unsaved copy in the add row.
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
            return (...args: unknown[]) => { writes.push({ method: k, args }); return (fn as (...a: unknown[]) => unknown).apply(t, args); };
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

let plain: Api;
beforeEach(() => { sessionStorage.clear(); writes = []; plain = createFixtureApi({ signedIn: true }); server.api = recording(plain); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const rowOf = async (label: RegExp) => (await screen.findByRole('checkbox', { name: label })).closest('tr') as HTMLTableRowElement;
const menu = () => screen.getByRole('menu');
const items = () => within(menu()).getAllByRole('menuitem').map((m) => `${m.querySelector('span')?.textContent}${m.getAttribute('aria-disabled') ? ' (off)' : ''}`);
const key = (k: string, init: KeyboardEventInit = {}) => fireEvent.keyDown(document.activeElement ?? document.body, { key: k, ...init });

describe('the row menu', () => {
  it('opens on a right-click with Edit, Mark cleared, Duplicate and Delete, makes the row current, and closes with Escape', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    const shown = fireEvent.contextMenu(fuel.cells[2] as HTMLElement, { clientX: 200, clientY: 300 });
    expect(shown).toBe(false);
    expect(menu().getAttribute('aria-label')).toBe('Actions for Coastline Fuel, $94.15');
    expect(items()).toEqual(['Edit', 'Split', 'Mark not cleared', 'Duplicate', 'Delete']);
    expect(fuel.className).toContain('cur');
    expect(document.activeElement?.textContent).toContain('Edit');
    key('ArrowDown');
    expect(document.activeElement?.textContent).toContain('Split');
    key('ArrowDown');
    expect(document.activeElement?.textContent).toContain('Mark not cleared');
    key('End');
    expect(document.activeElement?.textContent).toContain('Delete');
    key('Home');
    expect(document.activeElement?.textContent).toContain('Edit');
    key('Escape');
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('offers Approve on a row waiting for approval, and A approves it with an undo step', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Evergas/)).cells[2] as HTMLElement);
    expect(items()).toEqual(['Edit', 'Split', 'Approve', 'Mark cleared', 'Duplicate', 'Delete']);
    key('a');
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'clear', ids: [expect.any(String)] }] });
    expect(screen.queryByRole('menu')).toBeNull();
    await waitFor(() => expect(screen.getByRole('button', { name: /^Undo/ }).title).toBe('Undo approved Evergas, $171.30 (Ctrl+Z)'));
  });

  it('offers Approve on a waiting row that still needs a category too, and leaves it to the server to say whether it can be approved', async () => {
    // The client does not pre-empt a server rule (AGENTS.md): the mock-up's greyed-out Approve is not followed.
    open();
    fireEvent.contextMenu((await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/)).cells[2] as HTMLElement);
    expect(items()).toEqual(['Edit', 'Split', 'Approve', 'Mark cleared', 'Duplicate', 'Delete']);
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Approve/ }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'clear', ids: [expect.any(String)] }] });
  });

  it('on one of several ticked rows acts on them all, says how many, and offers both clear states when they differ', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    fireEvent.contextMenu((await rowOf(/^Select Corner Fruit Shop/)).cells[3] as HTMLElement);
    expect(menu().textContent).toContain('2 selected');
    expect(items()).toEqual(['Edit (off)', 'Split (off)', 'Mark cleared', 'Mark not cleared', 'Duplicate (off)', 'Delete']);
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Mark cleared/ }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'clear' }] });
    expect((writes[0]?.args[0] as { ids: string[] }).ids).toHaveLength(2);
  });

  it('on a reconciled row offers Edit, which opens the edit row at once, and Mark not cleared and Delete, which ask to unlock first', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Harvest Lane Grocer, −\$184\.20/)).cells[2] as HTMLElement);
    expect(items()).toEqual(['Edit', 'Split (off)', 'Mark not cleared', 'Duplicate', 'Delete']);
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Delete/ }));
    expect(await screen.findByRole('alertdialog', { name: 'Unlock and delete?' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(writes).toHaveLength(0);
    fireEvent.contextMenu((await rowOf(/^Select Harvest Lane Grocer, −\$184\.20/)).cells[2] as HTMLElement);
    key('e');
    expect(await screen.findByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('on a reconciled starting balance leads Edit to the edit row at once', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Starting balance/)).cells[2] as HTMLElement);
    expect(items()[0]).toBe('Edit');
    key('e');
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('Split chosen before the categories have arrived fills line 1 with the row\'s category when they do', async () => {
    const scoped = plain.forBudget(FIXTURE_BUDGET_ID);
    const real = scoped.listCategories.bind(scoped);
    let release: () => void = () => undefined;
    const gate = new Promise<void>((r) => { release = r; });
    vi.spyOn(scoped, 'listCategories').mockImplementation(async () => { await gate; return real(); });
    try {
      open();
      fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
      fireEvent.click(within(menu()).getByRole('menuitem', { name: /Split/ }));
      const lines = () => screen.getAllByRole('combobox', { name: /^Category, line/ }) as HTMLInputElement[];
      await waitFor(() => expect(lines()).toHaveLength(2));
      // Until the categories arrive the row's category has no full name to show.
      expect(lines()[0]?.value).not.toBe('Living: Fuel');
      await act(async () => { release(); await gate; });
      await waitFor(() => expect(lines().map((b) => b.value)).toEqual(['Living: Fuel', '']));
      expect(writes).toHaveLength(0);
    } finally { release(); }
  });

  it('Edit opened before the categories have arrived shows the row\'s category by its full name when they do', async () => {
    const scoped = plain.forBudget(FIXTURE_BUDGET_ID);
    const real = scoped.listCategories.bind(scoped);
    let release: () => void = () => undefined;
    const gate = new Promise<void>((r) => { release = r; });
    vi.spyOn(scoped, 'listCategories').mockImplementation(async () => { await gate; return real(); });
    try {
      open();
      fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
      key('e');
      const box = await screen.findByRole('combobox', { name: /^Category, Coastline Fuel/ }) as HTMLInputElement;
      await act(async () => { release(); await gate; });
      await waitFor(() => expect(box.value).toBe('Living: Fuel'));
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(screen.queryByRole('button', { name: 'Save' })).toBeNull());
      expect(screen.queryByRole('alert')).toBeNull();
    } finally { release(); }
  });

  it('is not offered while a row is being edited', async () => {
    open();
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    await screen.findByRole('button', { name: 'Save' });
    const shown = fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    expect(shown).toBe(true);
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('opens on the current row with the Menu key or Shift+F10', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    fireEvent.click(fuel);
    fireEvent.keyDown(document.body, { key: 'ContextMenu' });
    expect(menu().getAttribute('aria-label')).toBe('Actions for Coastline Fuel, $94.15');
    key('Escape');
    fireEvent.keyDown(document.body, { key: 'F10', shiftKey: true });
    expect(menu()).toBeTruthy();
  });
});

describe('Delete', () => {
  it('asks once in the bar above the list, deletes, and Ctrl+Z puts it back', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Coastline Fuel/)).cells[2] as HTMLElement);
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Delete/ }));
    const bar = screen.getByRole('alertdialog');
    expect(bar.querySelector('b')?.textContent).toBe('Delete Coastline Fuel, $94.15?');
    // The safe choice is not where the focus starts: "Yes, delete" is, as in the mock-up.
    expect(document.activeElement?.textContent).toBe('Yes, delete');
    expect(writes).toHaveLength(0);
    fireEvent.click(within(bar).getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(writes).toEqual([{ method: 'deleteTransaction', args: [expect.any(String)] }]));
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: /^Select Coastline Fuel/ })).toBeNull());
    expect(screen.queryByRole('alertdialog')).toBeNull();
    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    expect(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ })).toBeTruthy();
  });

  it('with the Delete key on the current row names the other side of a transfer, and Keep leaves it', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Transfer to Offset/));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    const bar = screen.getByRole('alertdialog');
    const question = bar.querySelector('b')?.textContent ?? '';
    expect(question.startsWith('Delete Transfer to Offset, $')).toBe(true);
    expect(question.endsWith(' and the other side of the transfer?')).toBe(true);
    fireEvent.click(within(bar).getByRole('button', { name: 'Keep' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(writes).toHaveLength(0);
  });

  it('on a ticked row of a group acts on the group, from the key and from the selection bar', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    // Ticking a row makes it the current row.
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    expect(screen.getByRole('alertdialog').textContent).toContain('Delete these 2 transactions?');
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    // Escape took the question away and left the selection.
    fireEvent.click(within(screen.getByRole('toolbar', { name: /selected/ })).getByRole('button', { name: 'Delete' }));
    const bar = screen.getByRole('alertdialog');
    expect(bar.textContent).toContain('Delete these 2 transactions?');
    fireEvent.click(within(bar).getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'delete' }] });
  });

  it('with one row ticked and the current row elsewhere, names and deletes the current row', async () => {
    const fuel = (await plain.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.find((t) => t.payeeName === 'Coastline Fuel' && t.amountCents === -9415);
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    fireEvent.click(await rowOf(/^Select Coastline Fuel, −\$94\.15/));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    expect(screen.getByRole('alertdialog').querySelector('b')?.textContent).toBe('Delete Coastline Fuel, $94.15?');
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(writes).toEqual([{ method: 'deleteTransaction', args: [fuel?.id] }]));
  });

  it('on a group with a transfer says how many other sides go too', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Transfer to Offset/ }));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    expect(screen.getByRole('alertdialog').querySelector('b')?.textContent).toBe('Delete these 2 transactions, and the other side of 1 transfer?');
  });

  it('while asking, leaves every other register key alone; Escape keeps, Enter deletes, and the focus goes back to the row', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    expect(screen.getByRole('alertdialog')).toBeTruthy();
    for (const k of ['e', 'n', 'c', 'a', 'd', 'r', 'ArrowDown', ' ']) fireEvent.keyDown(document.body, { key: k });
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: /^Date, new transaction/ })).toBeNull();
    expect(screen.queryByRole('region', { name: 'Reconcile' })).toBeNull();
    expect((await rowOf(/^Select Coastline Fuel/)).className).toContain('cur');
    expect(screen.queryByRole('checkbox', { name: /^Select Coastline Fuel/, checked: true })).toBeNull();
    expect(writes).toHaveLength(0);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    // On the row's tick box, where Space ticks the row, never on its keyboard-only Edit control, where Space opens it.
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Select Coastline Fuel/));
    expect((document.activeElement as HTMLInputElement).type).toBe('checkbox');
    fireEvent.keyDown(document.body, { key: 'Delete' });
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(writes).toEqual([{ method: 'deleteTransaction', args: [expect.any(String)] }]));
    await waitFor(() => expect(document.activeElement?.closest('tr')?.className).toContain('cur'));
  });

  it('leaves the register\'s keys working from the row\'s tick box once the question closes, and Space there is the tick box\'s own', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    fireEvent.keyDown(document.body, { key: 'Escape' });
    const box = await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ });
    await waitFor(() => expect(document.activeElement).toBe(box));
    // Space is left to the box (the browser turns it into a click on it), so the page does not tick the row a second time.
    expect(fireEvent.keyDown(box, { key: ' ' })).toBe(true);
    fireEvent.click(box);
    expect((box as HTMLInputElement).checked).toBe(true);
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    // The register's own keys still act from there.
    const at = (await rowOf(/^Select Coastline Fuel/)).rowIndex;
    expect(fireEvent.keyDown(box, { key: 'ArrowDown' })).toBe(false);
    await waitFor(() => expect((document.querySelector('.reg tbody tr.cur') as HTMLTableRowElement | null)?.rowIndex).toBeGreaterThan(at));
  });

  it('moves the focus with the current row when an arrow is pressed on a tick box, so Space ticks the row highlighted', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    fireEvent.keyDown(document.body, { key: 'Escape' });
    const box = await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ });
    await waitFor(() => expect(document.activeElement).toBe(box));
    fireEvent.keyDown(box, { key: 'ArrowDown' });
    await waitFor(() => expect(document.activeElement).not.toBe(box));
    const now = document.activeElement as HTMLInputElement;
    expect(now.type).toBe('checkbox');
    expect(now.closest('tr')?.className).toContain('cur');
    fireEvent.keyDown(now, { key: 'ArrowUp' });
    await waitFor(() => expect(document.activeElement).toBe(box));
    expect(box.closest('tr')?.className).toContain('cur');
  });

  it('makes a tick box\'s row current when the box is reached by Tab, so the arrows move from that row', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    const ticked = () => [...document.querySelectorAll<HTMLTableRowElement>('.reg tbody tr')].filter((r) => r.querySelector('input[type=checkbox]'));
    await waitFor(() => expect(ticked().length).toBeGreaterThan(5));
    const cur = ticked().findIndex((r) => r.className.includes('cur'));
    // A box three rows away, reached by Tab: focusing it makes its row the current row.
    const away = cur + 3 < ticked().length - 1 ? cur + 3 : cur - 3;
    const box = ticked()[away]?.querySelector('input[type=checkbox]') as HTMLInputElement;
    act(() => box.focus());
    await waitFor(() => expect(ticked()[away]?.className).toContain('cur'));
    expect(ticked()[cur]?.className).not.toContain('cur');
    expect(fireEvent.keyDown(box, { key: 'ArrowDown' })).toBe(false);
    await waitFor(() => expect(ticked().findIndex((r) => r.className.includes('cur'))).toBe(away + 1));
    await waitFor(() => expect(document.activeElement).toBe(ticked()[away + 1]?.querySelector('input[type=checkbox]')));
    expect(fireEvent.keyDown(document.activeElement as HTMLElement, { key: 'ArrowUp' })).toBe(false);
    await waitFor(() => expect(ticked().findIndex((r) => r.className.includes('cur'))).toBe(away));
  });

  /** Makes Coastline Fuel current with a click, then reaches another row's tick box as Tab would, without a click. */
  async function tabToBox(label: RegExp) {
    open();
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    const row = await rowOf(label);
    const box = within(row).getByRole('checkbox');
    act(() => box.focus());
    await waitFor(() => expect(row.className).toContain('cur'));
    expect((await rowOf(/^Select Coastline Fuel/)).className).not.toContain('cur');
    return box;
  }
  const idOf = async (payee: string) => {
    const found = (await plain.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.filter((t) => t.payeeName === payee);
    expect(found).toHaveLength(1);
    return found[0]?.id ?? '';
  };

  it('approves the row of a tick box reached by Tab with A, not the row that was current', async () => {
    const box = await tabToBox(/^Select Evergas/);
    const id = await idOf('Evergas');
    expect(fireEvent.keyDown(box, { key: 'a' })).toBe(false);
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'clear', ids: [id] }] });
  });

  it('marks the row of a tick box reached by Tab cleared or not with C, not the row that was current', async () => {
    const box = await tabToBox(/^Select Corner Fruit Shop/);
    const id = await idOf('Corner Fruit Shop');
    expect(fireEvent.keyDown(box, { key: 'c' })).toBe(false);
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toBe(id);
  });

  it('duplicates the row of a tick box reached by Tab with D, not the row that was current', async () => {
    const box = await tabToBox(/^Select Corner Fruit Shop/);
    expect(fireEvent.keyDown(box, { key: 'd' })).toBe(false);
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    expect((payee as HTMLInputElement).value).toBe('Corner Fruit Shop');
  });

  it.each(['e', 'Enter'])('opens the row of a tick box reached by Tab with %s, not the row that was current', async (k) => {
    const box = await tabToBox(/^Select Corner Fruit Shop/);
    expect(fireEvent.keyDown(box, { key: k })).toBe(false);
    await screen.findByRole('combobox', { name: /^Payee, Corner Fruit Shop/ });
    expect(screen.queryByRole('combobox', { name: /^Payee, Coastline Fuel/ })).toBeNull();
  });

  it('asks to delete the row of a tick box reached by Tab with Delete, not the row that was current', async () => {
    const box = await tabToBox(/^Select Corner Fruit Shop/);
    const id = await idOf('Corner Fruit Shop');
    expect(fireEvent.keyDown(box, { key: 'Delete' })).toBe(false);
    expect(screen.getByRole('alertdialog')).toBeTruthy();
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(writes).toEqual([{ method: 'deleteTransaction', args: [id] }]));
  });

  it('leaves every key on a tick box alone while a row is open, so Tab out of the open row cannot act on the list', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    await screen.findByRole('button', { name: 'Save' });
    const box = within(fuel).getByRole('checkbox');
    box.focus();
    for (const k of ['n', 'e', 'ArrowDown', 'ArrowUp', 'Delete', 'Escape', 'a', 'c', 'd']) expect(fireEvent.keyDown(box, { key: k })).toBe(true);
    expect(screen.getByRole('combobox', { name: /^Date, new transaction/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(document.activeElement).toBe(box);
    expect(writes).toHaveLength(0);
  });

  it('leaves every key on a tick box alone while a row is being edited, with nothing being added', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    const fruit = await rowOf(/^Select Corner Fruit Shop/);
    fireEvent.click(fruit.cells[2] as HTMLElement);
    fireEvent.click(fruit.cells[2] as HTMLElement);
    await screen.findByRole('combobox', { name: /^Payee, Corner Fruit Shop/ });
    expect(screen.queryByRole('combobox', { name: /^Date, new transaction/ })).toBeNull();
    const box = within(fuel).getByRole('checkbox');
    box.focus();
    for (const k of ['n', 'e', 'ArrowDown', 'ArrowUp', 'Delete', 'Escape', 'a', 'c', 'd']) expect(fireEvent.keyDown(box, { key: k })).toBe(true);
    expect(screen.getByRole('combobox', { name: /^Payee, Corner Fruit Shop/ })).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: /^Date, new transaction/ })).toBeNull();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(document.activeElement).toBe(box);
    expect(writes).toHaveLength(0);
  });

  it('leaves Ctrl+Z and Ctrl+Y alone while it asks', async () => {
    const undo = vi.spyOn(plain.forBudget(FIXTURE_BUDGET_ID), 'undoStep');
    const redo = vi.spyOn(plain.forBudget(FIXTURE_BUDGET_ID), 'redoStep');
    open();
    // A step to undo first: Corner Fruit Shop marked cleared with C.
    fireEvent.click(await rowOf(/^Select Corner Fruit Shop/));
    fireEvent.keyDown(document.body, { key: 'c' });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('aria-disabled')).not.toBe('true'));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    expect(screen.getByRole('alertdialog')).toBeTruthy();
    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    fireEvent.keyDown(document.body, { key: 'y', ctrlKey: true });
    fireEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(undo).not.toHaveBeenCalled();
    expect(redo).not.toHaveBeenCalled();
    expect(screen.getByRole('alertdialog')).toBeTruthy();
    // Once it closes, Ctrl+Z works again.
    fireEvent.keyDown(document.body, { key: 'Escape' });
    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    await waitFor(() => expect(undo).toHaveBeenCalledTimes(1));
  });

  it('ignores an Enter that is only a held key repeating, so a delete is never confirmed unread', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    const yes = screen.getByRole('button', { name: 'Yes, delete' });
    // A held key: the page's own Enter, and the press the browser would turn into a click on the focused button.
    fireEvent.keyDown(document.body, { key: 'Enter', repeat: true });
    expect(fireEvent.keyDown(yes, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(yes, { key: ' ', repeat: true })).toBe(false);
    expect(screen.getByRole('alertdialog')).toBeTruthy();
    expect(writes).toHaveLength(0);
    // A fresh press still confirms.
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(writes).toEqual([{ method: 'deleteTransaction', args: [expect.any(String)] }]));
  });

  it('is gone from the edit row', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    fireEvent.click(fuel); fireEvent.click(fuel);
    await screen.findByRole('button', { name: 'Save' });
    expect(screen.queryByRole('button', { name: 'Delete' })).toBeNull();
  });
});

describe('Duplicate', () => {
  it('opens an unsaved copy in the add row, dated today, on its Date with the calendar open; Save writes it', async () => {
    open();
    fireEvent.click(await rowOf(/^Select Evergas/));
    fireEvent.keyDown(document.body, { key: 'd' });
    const date = await screen.findByRole('combobox', { name: /^Date, new transaction/ });
    await waitFor(() => expect(document.activeElement).toBe(date));
    expect(date.getAttribute('aria-expanded')).toBe('true');
    expect((date as HTMLInputElement).value).toBe(numericDate(today()));
    expect((screen.getByRole('combobox', { name: /^Payee, new transaction/ }) as HTMLInputElement).value).toBe('Evergas');
    expect((screen.getByRole('combobox', { name: /^Category, new transaction/ }) as HTMLInputElement).value).toBe('Bills: Utilities: Gas');
    expect((screen.getByRole('textbox', { name: /^Note, new transaction/ }) as HTMLInputElement).value).toContain('Quarterly bill');
    expect((screen.getByRole('textbox', { name: /^Amount out, new transaction/ }) as HTMLInputElement).value).toBe('171.30');
    expect(writes).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    // The bank row's importer-only fields (its import id, waiting for approval) are not copied.
    expect(writes[0]?.args[0]).toEqual({
      accountId: 'everyday', date: toIso(today()), amountCents: -17130,
      payeeName: 'Evergas', categoryId: 'gas', memo: expect.stringContaining('Quarterly bill'),
    });
  });

  it('copies a split\'s lines and a transfer from the menu', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/)).cells[2] as HTMLElement);
    key('d');
    await screen.findByRole('combobox', { name: /^Date, new transaction/ });
    expect((screen.getByRole('combobox', { name: /^Category, new transaction/ }) as HTMLInputElement).value).toBe('Split');
    expect(screen.getAllByRole('combobox', { name: /^Category, line/ }).map((b) => (b as HTMLInputElement).value)).toEqual(['Living: Groceries', 'Living: Household']);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    fireEvent.contextMenu((await rowOf(/^Select Transfer to Offset/)).cells[2] as HTMLElement);
    key('d');
    expect((await screen.findByRole('combobox', { name: /^Payee, new transaction/ }) as HTMLInputElement).value).toBe('Transfer: Offset');
    expect(writes).toHaveLength(0);
  });
});

describe('the shortcut letters', () => {
  it('A and C act on the ticked rows when the current row is one of them, otherwise on the current row alone', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Evergas/ }));
    fireEvent.click(await rowOf(/^Select Coastline Fuel/));
    // Coastline Fuel is current and not ticked: A acts on it alone, and it waits for nothing.
    fireEvent.keyDown(document.body, { key: 'a' });
    expect(await screen.findByText('Nothing here needs approving')).toBeTruthy();
    expect(writes).toHaveLength(0);
    // With Evergas and Corner Fruit Shop ticked and Evergas current, C marks both cleared.
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ }));
    fireEvent.click(await rowOf(/^Select Evergas/));
    fireEvent.keyDown(document.body, { key: 'c' });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'clear' }] });
    expect((writes[0]?.args[0] as { ids: string[] }).ids).toHaveLength(2);
  });

  it('do nothing while typing or with a modifier', async () => {
    open();
    // Evergas waits for approval and is not cleared, so A or C reaching it would write.
    fireEvent.click(await rowOf(/^Select Evergas/));
    for (const init of [{ ctrlKey: true }, { altKey: true }, { metaKey: true }, { shiftKey: true }]) {
      fireEvent.keyDown(document.body, { key: 'd', ...init });
      fireEvent.keyDown(document.body, { key: 'Delete', ...init });
      fireEvent.keyDown(document.body, { key: 'a', ...init });
      fireEvent.keyDown(document.body, { key: 'c', ...init });
    }
    expect(screen.queryByRole('combobox', { name: /^Date, new transaction/ })).toBeNull();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    const search = screen.getByRole('searchbox', { name: 'Search' });
    search.focus();
    fireEvent.keyDown(search, { key: 'd' });
    fireEvent.keyDown(search, { key: 'Delete' });
    expect(screen.queryByRole('combobox', { name: /^Date, new transaction/ })).toBeNull();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(writes).toHaveLength(0);
  });
});
