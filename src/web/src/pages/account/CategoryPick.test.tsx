import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { Api, BudgetApi } from '../../api/api';
import type { CategoryGroup } from '../../api/types';
import { recording } from '../../testApi';
import { answersOf, chooseFrom, listOfBox } from '../../testLists';

// The two places outside the edit row that give a row a category on an account (owner, 1 January 2027; SPEC, the register):
// the box on a row with none, and the selection bar's Change category. Both search as the edit row's Category box does. They were
// the browser's own drop-downs, which jump to names that begin with what is typed, and every name begins with its group.
const server = vi.hoisted(() => ({ api: undefined as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');
const { CategoryPick } = await import('./CategoryPick');
const { categoryOptions, pickOptions } = await import('./categoryOptions');
const { entryOptions } = await import('../../register/entry');

const WRITES: ReadonlySet<keyof BudgetApi> = new Set(['updateTransaction', 'bulkTransactions', 'deleteTransaction'] as const);
let writes: { method: keyof BudgetApi; args: unknown[] }[] = [];
let groups: CategoryGroup[] = [];
beforeEach(async () => {
  sessionStorage.clear();
  writes = [];
  const api = createFixtureApi({ signedIn: true });
  groups = await api.forBudget(FIXTURE_BUDGET_ID).listCategories();
  server.api = recording(api, WRITES, (w) => writes.push(w));
});
afterEach(() => { cleanup(); localStorage.clear(); });

const open = () => { openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`); };
const rowBox = () => screen.findByRole<HTMLInputElement>('combobox', { name: 'Category for Harvest Lane Grocer' });
const type = (box: HTMLElement, value: string) => fireEvent.change(box, { target: { value } });

describe('the category box on a row with none', () => {
  it('finds a category by any part of its name, and Enter gives it to the row', async () => {
    open();
    const box = await rowBox();
    fireEvent.focus(box);
    type(box, 'ocer');
    await waitFor(() => expect(answersOf(box)).toEqual(['Living: Groceries']));
    fireEvent.keyDown(box, { key: 'Enter' });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'groceries' });
    expect(await screen.findByText('Harvest Lane Grocer is now Living: Groceries')).toBeTruthy();
  });

  it('offers Unallocated and every category, and never Split', async () => {
    open();
    const box = await rowBox();
    fireEvent.focus(box);
    await waitFor(() => expect(answersOf(box)).toContain('Bills: Utilities: Gas'));
    expect(answersOf(box)[0]).toBe('Unallocated');
    expect(answersOf(box)).not.toContain('Split');
  });

  it('a click in it on the current row, which a click anywhere else opens, leaves the row as it is', async () => {
    open();
    const box = await rowBox();
    fireEvent.focus(within(box.closest('tr') as HTMLElement).getByRole('checkbox'));
    fireEvent.click(box);
    expect(box.isConnected).toBe(true);
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });

  it('an answer clicked is given to the row', async () => {
    open();
    const box = await rowBox();
    fireEvent.focus(box);
    await waitFor(() => expect(answersOf(box)).toContain('Living: Household'));
    fireEvent.click(listOfBox(box)?.querySelector('[data-label="Living: Household"]') as HTMLElement);
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'household' });
  });

  it('a right-click in its list opens no row menu', async () => {
    open();
    const box = await rowBox();
    fireEvent.focus(box);
    await waitFor(() => expect(answersOf(box)).toContain('Living: Household'));
    fireEvent.contextMenu(listOfBox(box)?.querySelector('[data-label="Living: Household"]') as HTMLElement);
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('left with something typed, it sends nothing and is empty again', async () => {
    open();
    const box = await rowBox();
    fireEvent.focus(box);
    type(box, 'Living: Groceries');
    await waitFor(() => expect(answersOf(box)).toEqual(['Living: Groceries']));
    fireEvent.blur(box);
    expect(box.value).toBe('');
    expect(listOfBox(box)).toBeNull();
    expect(writes).toHaveLength(0);
  });
});

describe('a box whose choice is written at once', () => {
  const key = (box: HTMLElement, k: string) => fireEvent.keyDown(box, { key: k });
  /** The row's own box, and All accounts' selection bar's. */
  const boxes: [string, () => Promise<HTMLInputElement>][] = [
    ['a row’s', async () => { open(); return rowBox(); }],
    ['All accounts’ bar’s', async () => {
      openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/all`);
      fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
      return screen.findByRole<HTMLInputElement>('combobox', { name: 'Change the category of the selected transactions' });
    }],
  ];
  /** What the first write says, once there is one: a write the keys before it had wrongly sent would be there first. */
  const first = async () => { await waitFor(() => expect(writes.length).toBeGreaterThan(0)); return JSON.stringify(writes[0]?.args); };

  it.each(boxes)('%s writes nothing when Tab leaves it: with part of a name typed, or with everything erased', async (_, get) => {
    const box = await get();
    fireEvent.focus(box);
    await waitFor(() => expect(answersOf(box)).toContain('Bills: Utilities: Gas'));
    type(box, 'ga');
    key(box, 'Tab');
    expect(listOfBox(box)).toBeNull();
    type(box, 'g'); type(box, '');
    key(box, 'Tab');
    await chooseFrom(box, 'Living: Groceries');
    expect(await first()).toContain('"categoryId":"groceries"');
  });

  it.each(boxes)('%s writes nothing on Enter while what is typed is blank, until an answer is reached with the arrows', async (_, get) => {
    const box = await get();
    fireEvent.focus(box);
    await waitFor(() => expect(answersOf(box)).toContain('Bills: Utilities: Gas'));
    type(box, ' ');
    expect(box.getAttribute('aria-activedescendant')).toBeNull();
    key(box, 'Enter');
    fireEvent.click(box);
    key(box, 'ArrowDown');
    key(box, 'ArrowDown');
    key(box, 'Enter');
    // The second answer, the first category; the first is Unallocated, which would make the row income.
    expect(await first()).toContain('"categoryId":"power"');
  });

  const filter: typeof boxes[number] = ['All accounts’ category filter’s', async () => {
    openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/all`);
    await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ });
    return screen.findByRole<HTMLInputElement>('combobox', { name: 'Category' });
  }];
  it.each([...boxes, filter])('%s keeps an Enter that names nothing, so it never answers a question asked in the bar above', async (_, get) => {
    const box = await get();
    fireEvent.focus(box);
    await waitFor(() => expect(answersOf(box)).toContain('Living: Groceries'));
    type(box, 'grocries');
    expect(fireEvent.keyDown(box, { key: 'Enter' })).toBe(false);
    expect(fireEvent.keyDown(box, { key: 'Enter' })).toBe(false);
  });
});

describe('All accounts’ date filters', () => {
  it('keep their own Enter, so it never answers a question asked in the bar above, and take the date typed', async () => {
    openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/all`);
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.keyDown(document.body, { key: 'Delete' });
    await screen.findByRole('alertdialog');
    const from = screen.getByRole<HTMLInputElement>('combobox', { name: 'From' });
    fireEvent.focus(from);
    fireEvent.keyDown(from, { key: 'Escape' });
    type(from, '01/12/2026');
    expect(fireEvent.keyDown(from, { key: 'Enter' })).toBe(false);
    // The filter took it: its Clear is there.
    expect(await screen.findByRole('button', { name: 'Clear the from filter' })).toBeTruthy();
    expect(writes).toEqual([]);
  });
});

describe('the selection bar’s Change category', () => {
  const bar = async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    return screen.findByRole<HTMLInputElement>('combobox', { name: 'New category for the selected transactions' });
  };
  const apply = () => screen.getByRole<HTMLButtonElement>('button', { name: 'Apply' });

  it('opens on its list, finds a category by any part of its name, and Apply sends it', async () => {
    const box = await bar();
    expect(document.activeElement).toBe(box);
    await waitFor(() => expect(answersOf(box)).toContain('Living: Groceries'));
    type(box, 'ocer');
    expect(answersOf(box)).toEqual(['Living: Groceries']);
    // Text that names no category is not a choice.
    expect(apply().disabled).toBe(true);
    fireEvent.keyDown(box, { key: 'Enter' });
    expect(box.value).toBe('Living: Groceries');
    expect(writes).toHaveLength(0);
    fireEvent.click(apply());
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[0]).toMatchObject({ action: 'setCategory', categoryId: 'groceries' });
  });

  it('typing over a chosen category takes the choice away, so Apply never sends what the box no longer says', async () => {
    const box = await bar();
    await chooseFrom(box, 'Living: Groceries');
    expect(apply().disabled).toBe(false);
    type(box, 'fue');
    expect(apply().disabled).toBe(true);
  });

  it('after a choice its words are selected, so typing replaces them', async () => {
    const box = await bar();
    await chooseFrom(box, 'Living: Groceries');
    expect([box.selectionStart, box.selectionEnd]).toEqual([0, 'Living: Groceries'.length]);
  });

  it('takes every letter typed after the same answer is chosen again', async () => {
    const box = await bar();
    await chooseFrom(box, 'Living: Groceries');
    fireEvent.click(box);
    fireEvent.keyDown(box, { key: 'Enter' });
    type(box, 'f');
    expect([box.selectionStart, box.selectionEnd]).not.toEqual([0, 1]);
  });

  it('starts empty each time it is opened', async () => {
    const box = await bar();
    await chooseFrom(box, 'Living: Groceries');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    expect((await screen.findByRole<HTMLInputElement>('combobox', { name: 'New category for the selected transactions' })).value).toBe('');
    expect(apply().disabled).toBe(true);
  });
});

describe('a category box', () => {
  const draw = (props: { inert?: boolean } = {}) => {
    const onChoose = vi.fn();
    render(<CategoryPick aria-label="Pick" groups={groups} options={pickOptions(entryOptions(categoryOptions(groups)))} text="" onText={() => undefined} onChoose={onChoose} {...props} />);
    return { box: screen.getByRole<HTMLInputElement>('combobox', { name: 'Pick' }), onChoose };
  };

  it('opens its list again when it is clicked with the list closed', () => {
    const { box } = draw();
    fireEvent.focus(box);
    fireEvent.keyDown(box, { key: 'Escape' });
    expect(listOfBox(box)).toBeNull();
    fireEvent.click(box);
    expect(listOfBox(box)).not.toBeNull();
  });

  it('a held Enter chooses nothing', () => {
    const { box, onChoose } = draw();
    fireEvent.focus(box);
    type(box, 'groceries');
    expect(fireEvent.keyDown(box, { key: 'Enter', repeat: true })).toBe(false);
    expect(onChoose).not.toHaveBeenCalled();
    fireEvent.keyDown(box, { key: 'Enter' });
    expect(onChoose).toHaveBeenCalledExactlyOnceWith('groceries', 'Living: Groceries');
  });

  it('chooses nothing while the rows are borrowed from the last read', () => {
    const { box, onChoose } = draw({ inert: true });
    fireEvent.focus(box);
    type(box, 'groceries');
    fireEvent.keyDown(box, { key: 'Enter' });
    expect(onChoose).not.toHaveBeenCalled();
  });
});
