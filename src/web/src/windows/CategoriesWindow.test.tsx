import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';
import type { BudgetMonth, CategoryOrderRequest } from '../api/types';
import { gettingStartedKey } from '../budgets/paths';

// The Categories window (owner, 2 December 2026; mockups/assets/windows.js): what was the Categories section of Budget
// settings, as a window over the page, saving every change as it is made, with Move to on every category and line item.
// The whole app runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { App } = await import('../App');
const { ApiError } = await import('../api/api');
const { findCategory } = await import('../budget/logic');
const { formatMoney } = await import('../money');
const { today } = await import('../clock');
const { toIsoMonth } = await import('../dates');
const { keys } = await import('../queries');
const { anyHideSending } = await import('../budget/hideSending');

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const trial = () => server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
const win = () => within(screen.getByRole('dialog', { name: 'Categories' }));
const group = (name: string) => within(win().getByRole('group', { name: `Group ${name}` }));
/** The row of a category or line item in the window, by its name, or by its box while the name is being changed. */
const row = (name: string) => within(must([...screen.getByRole('dialog', { name: 'Categories' }).querySelectorAll<HTMLElement>('li.mrow')]
  .find((li) => li.querySelector('.mname')?.textContent === name || li.querySelector(`input[aria-label="New name for ${name}"]`))));
/** A row's ⋯ (a category's or line item's by its name, a group's as `group {name}`), which opens its row menu (owner, 21 December 2026). */
const more = (name: string) => win().getByRole('button', { name: `More for ${name}` });
/** Opens the row menu of `name` from its ⋯ and chooses `item`. */
function choose(name: string, item: string) {
  fireEvent.click(more(name));
  fireEvent.click(within(screen.getByRole('menu')).getByRole('menuitem', { name: item }));
}

/** Opens the budget page of `budgetId` and the Categories window from its budget menu, and waits for the groups. */
async function categories(budgetId = FIXTURE_BUDGET_ID, firstGroup = 'Bills') {
  const qc = open(`/b/${budgetId}/budget`);
  const name = budgetId === FIXTURE_BUDGET_ID ? 'Household' : 'Trying things out';
  fireEvent.click(await screen.findByRole('button', { name: `${name}: budget menu` }));
  fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
  await win().findByRole('group', { name: `Group ${firstGroup}` });
  return qc;
}
function add(box: HTMLElement, text: string) {
  fireEvent.change(box, { target: { value: text } });
  fireEvent.click(within(must(box.closest('form'))).getByRole('button', { name: 'Add' }));
}
/** Starts a rename of a category or line item, types `to` and presses Enter. */
function renameTo(name: string, to: string, how: 'Enter' | 'blur' = 'Enter') {
  fireEvent.click(win().getByRole('button', { name: `Rename ${name}` }));
  const box = win().getByLabelText(`New name for ${name}`);
  fireEvent.change(box, { target: { value: to } });
  if (how === 'Enter') fireEvent.keyDown(box, { key: 'Enter' }); else fireEvent.blur(box);
  return box;
}

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the Categories window', () => {
  it('holds the category editor: its groups, categories and line items, and the add boxes', async () => {
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    expect(win().getByText('Food and drink')).toBeTruthy();
    expect(win().getByLabelText('New group, such as Bills or Living')).toBeTruthy();
    expect(win().getByText(/^Money goes to a category, or to its line items if it has any\./)).toBeTruthy();
    const tip = win().getByRole('button', { name: 'About hiding categories' });
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.textContent).toContain('Hidden categories leave the budget page and its totals.');
  });

  it('sends each change to a group to the budget on screen, and to no other', async () => {
    const createGroup = vi.spyOn(trial(), 'createCategoryGroup');
    const updateGroup = vi.spyOn(trial(), 'updateCategoryGroup');
    const orderGroups = vi.spyOn(trial(), 'orderCategoryGroups');
    const homeCalls = [vi.spyOn(home(), 'createCategoryGroup'), vi.spyOn(home(), 'updateCategoryGroup'), vi.spyOn(home(), 'orderCategoryGroups')];
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');

    add(win().getByLabelText('New group, such as Bills or Living'), 'Fun');
    await waitFor(() => expect(createGroup).toHaveBeenCalledWith({ name: 'Fun' }));
    expect(await win().findByRole('group', { name: 'Group Fun' })).toBeTruthy();
    expect((win().getByLabelText('New group, such as Bills or Living') as HTMLInputElement).value).toBe('');

    fireEvent.click(win().getByRole('button', { name: 'Rename group Fun' }));
    const box = win().getByLabelText('New name for Fun');
    fireEvent.change(box, { target: { value: 'Treats' } });
    fireEvent.keyDown(box, { key: 'Enter' });
    await waitFor(() => expect(updateGroup).toHaveBeenCalledWith(expect.any(String), { name: 'Treats' }));
    expect(await win().findByRole('group', { name: 'Group Treats' })).toBeTruthy();

    fireEvent.click(win().getByRole('button', { name: 'Move group Day to day down' }));
    // One write with every group in its new order (SPEC 4.32), the new group Treats included.
    await waitFor(() => expect(orderGroups).toHaveBeenCalledTimes(1));
    expect(orderGroups.mock.calls[0]?.[0]).toEqual(['tr-debt', 'tr-day', expect.any(String)]);
    expect(orderGroups.mock.calls[0]?.[1]).toEqual(['tr-day', 'tr-debt', expect.any(String)]);
    expect(updateGroup).toHaveBeenCalledTimes(1);
    for (const spy of homeCalls) expect(spy).not.toHaveBeenCalled();
  });

  it('sends each change to a category or line item to the budget on screen, and to no other', async () => {
    const create = vi.spyOn(trial(), 'createCategory');
    const update = vi.spyOn(trial(), 'updateCategory');
    const remove = vi.spyOn(trial(), 'deleteCategory');
    const hideSpy = vi.spyOn(trial(), 'hideCategory');
    const order = vi.spyOn(trial(), 'orderCategories');
    const homeCalls = [vi.spyOn(home(), 'createCategory'), vi.spyOn(home(), 'updateCategory'), vi.spyOn(home(), 'deleteCategory'), vi.spyOn(home(), 'hideCategory'),
      vi.spyOn(home(), 'orderCategories')];
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    const day = () => group('Day to day');

    add(day().getByLabelText('New category in Day to day'), 'Books');
    await waitFor(() => expect(create).toHaveBeenCalledWith({ groupId: 'tr-day', name: 'Books' }));
    expect(await day().findByText('Books')).toBeTruthy();

    renameTo('Books', 'Reading');
    await waitFor(() => expect(update).toHaveBeenCalledWith(expect.any(String), { name: 'Reading' }));
    expect(await day().findByText('Reading')).toBeTruthy();

    fireEvent.click(day().getByRole('button', { name: 'Move Food and drink down' }));
    // One write with the group's top-level categories in their new order, the hidden Gym and the new Reading included (SPEC 4.32).
    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    expect(order.mock.calls[0]?.[0]).toEqual({ groupId: 'tr-day', parentId: null, ids: ['tr-hobbies', 'tr-food', 'tr-storage', 'tr-locker', 'tr-gym', expect.any(String)],
      from: ['tr-food', 'tr-hobbies', 'tr-storage', 'tr-locker', 'tr-gym', expect.any(String)] });
    expect(update.mock.calls.some(([, body]) => 'sortOrder' in body)).toBe(false);

    // Hobbies holds money this month: Hide asks first (below), then returns it and hides in one write.
    choose('Hobbies', 'Hide');
    fireEvent.click(await day().findByRole('button', { name: 'Return to Unallocated, then hide' }), { detail: 1 });
    await waitFor(() => expect(hideSpy).toHaveBeenCalledWith(expect.any(String), 'tr-hobbies', 'month', 'now'));
    expect(await day().findByRole('button', { name: 'Show Hobbies' })).toBeTruthy();

    choose('Reading', 'Add a line item');
    add(day().getByLabelText('New line item in Reading'), 'Magazines');
    await waitFor(() => expect(create).toHaveBeenCalledWith({ groupId: 'tr-day', parentId: expect.any(String), name: 'Magazines' }));
    expect(await day().findByText('Magazines')).toBeTruthy();

    // Delete asks first, inside the window.
    choose('Magazines', 'Delete…');
    expect(remove).not.toHaveBeenCalled();
    expect(row('Magazines').getByRole('alert').textContent).toBe('Delete Magazines?');
    fireEvent.click(day().getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith(expect.any(String)));
    await waitFor(() => expect(day().queryByText('Magazines')).toBeNull());
    for (const spy of homeCalls) expect(spy).not.toHaveBeenCalled();
  });

  it('Cancel puts the row back as it was and sends nothing', async () => {
    const remove = vi.spyOn(trial(), 'deleteCategory');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    choose('Hobbies', 'Delete…');
    fireEvent.click(win().getByRole('button', { name: 'Cancel' }));
    expect(document.activeElement).toBe(more('Hobbies'));
    expect(remove).not.toHaveBeenCalled();
  });
});

describe('renaming in the Categories window', () => {
  it('saves on leaving the box, as Enter does', async () => {
    const update = vi.spyOn(trial(), 'updateCategory');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    renameTo('Hobbies', 'Crafts', 'blur');
    await waitFor(() => expect(update).toHaveBeenCalledWith('tr-hobbies', { name: 'Crafts' }));
    expect(await win().findByText('Crafts')).toBeTruthy();
    expect(win().queryByLabelText('New name for Hobbies')).toBeNull();
  });

  it('Escape puts the old name back and leaves the window open; the next Escape closes it', async () => {
    const update = vi.spyOn(trial(), 'updateCategory');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    fireEvent.click(win().getByRole('button', { name: 'Rename Hobbies' }));
    const box = win().getByLabelText('New name for Hobbies');
    expect(document.activeElement).toBe(box);
    fireEvent.change(box, { target: { value: 'Crafts' } });
    fireEvent.keyDown(box, { key: 'Escape' });
    expect(win().queryByLabelText('New name for Hobbies')).toBeNull();
    expect(win().getByText('Hobbies')).toBeTruthy();
    expect(document.activeElement).toBe(win().getByRole('button', { name: 'Rename Hobbies' }));
    expect(update).not.toHaveBeenCalled();
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
  });

  it('a held Enter saves once', async () => {
    const update = vi.spyOn(trial(), 'updateCategory');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    fireEvent.click(win().getByRole('button', { name: 'Rename Hobbies' }));
    const box = win().getByLabelText('New name for Hobbies');
    fireEvent.change(box, { target: { value: 'Crafts' } });
    fireEvent.keyDown(box, { key: 'Enter', repeat: true });
    // A repeat on its own sends nothing.
    expect(update).not.toHaveBeenCalled();
    fireEvent.keyDown(box, { key: 'Enter' });
    fireEvent.keyDown(box, { key: 'Enter', repeat: true });
    expect(await win().findByText('Crafts')).toBeTruthy();
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('Escape in a group’s rename box puts the name back and sends nothing', async () => {
    const update = vi.spyOn(trial(), 'updateCategoryGroup');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    fireEvent.click(win().getByRole('button', { name: 'Rename group Day to day' }));
    const box = win().getByLabelText('New name for Day to day');
    fireEvent.change(box, { target: { value: 'Everyday' } });
    fireEvent.keyDown(box, { key: 'Escape' });
    expect(win().getByRole('group', { name: 'Group Day to day' })).toBeTruthy();
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
    expect(update).not.toHaveBeenCalled();
  });

  it('a window closed by Escape does not save a rename box left changed', async () => {
    const update = vi.spyOn(trial(), 'updateCategory');
    const qc = await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    fireEvent.click(win().getByRole('button', { name: 'Rename Hobbies' }));
    fireEvent.change(win().getByLabelText('New name for Hobbies'), { target: { value: 'Crafts' } });
    fireEvent.keyDown(screen.getByRole('dialog', { name: 'Categories' }), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
    // Once nothing is being read (a save would have been sent and refreshed by then), nothing was saved.
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(update).not.toHaveBeenCalled();
  });

  it('closes the box as soon as the rename is saved, not after the categories are read again', async () => {
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    const t = trial();
    const original = t.listCategories.bind(t);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const list = vi.spyOn(t, 'listCategories').mockImplementation(async () => { await held; return original(); });
    try {
      renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(win().queryByLabelText('New name for Hobbies')).toBeNull());
      expect(list).toHaveBeenCalled();
      // An add box empties as soon as its category is saved, too, so typing in the gap is kept.
      add(group('Day to day').getByLabelText('New category in Day to day'), 'Books');
      await waitFor(() => expect((group('Day to day').getByLabelText('New category in Day to day') as HTMLInputElement).value).toBe(''));
    } finally {
      release();
    }
    expect(await win().findByText('Crafts')).toBeTruthy();
  });

  it('an unchanged name sends nothing', async () => {
    const update = vi.spyOn(trial(), 'updateCategory');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    renameTo('Hobbies', 'Hobbies');
    await waitFor(() => expect(win().queryByLabelText('New name for Hobbies')).toBeNull());
    expect(update).not.toHaveBeenCalled();
  });
});

describe('a rename box left while its save is on its way (one save-on-blur rule for every window)', () => {
  /** Holds the answer to the first rename of the trial budget until `release`; later renames are answered at once. */
  function holdFirstRename() {
    const t = trial();
    const real = t.updateCategory.bind(t);
    let release: () => void = () => undefined;
    const gate = new Promise<void>((r) => { release = r; });
    const update = vi.spyOn(t, 'updateCategory').mockImplementation(async (...args) => {
      if (update.mock.calls.length === 1) await gate;
      return real(...args);
    });
    return { update, release: () => act(async () => { release(); await gate; }), releaseAll: () => release() };
  }

  it('sends what the box then holds once the answer comes, and closes when that is saved', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafty' } });
      fireEvent.blur(box);
      expect(hold.update).toHaveBeenCalledTimes(1);
      await hold.release();
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(2));
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafty' });
      expect(await win().findByText('Crafty')).toBeTruthy();
      expect(win().queryByRole('textbox', { name: /^New name for/ })).toBeNull();
    } finally { hold.releaseAll(); }
  });

  it('sends an edited name entered while the rename is being answered, once the answer comes', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafty' } });
      fireEvent.keyDown(box, { key: 'Enter' });
      expect(hold.update).toHaveBeenCalledTimes(1);
      await hold.release();
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(2));
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafty' });
      expect(await win().findByText('Crafty')).toBeTruthy();
    } finally { hold.releaseAll(); }
  });

  it('a box reopened on the same row before the answer never sends the old name back', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.keyDown(box, { key: 'Escape' });
      // Opened again from the data on screen, which still says Hobbies.
      fireEvent.click(win().getByRole('button', { name: 'Rename Hobbies' }));
      await hold.release();
      await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Renamed to Crafts'));
      fireEvent.blur(win().getByRole('textbox', { name: /^New name for/ }));
      expect(await win().findByText('Crafts')).toBeTruthy();
      expect(hold.update).toHaveBeenCalledTimes(1);
    } finally { hold.releaseAll(); }
  });

  it('a moved-off box reopened before its answer opens with what was typed in it, and its queued leave still sends that', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafty' } });
      fireEvent.blur(box);
      fireEvent.click(win().getByRole('button', { name: 'Rename Storage unit' }));
      fireEvent.click(win().getByRole('button', { name: 'Rename Hobbies' }));
      expect((win().getByRole('textbox', { name: 'New name for Hobbies' }) as HTMLInputElement).value).toBe('Crafty');
      await hold.release();
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(2));
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafty' });
      expect(await win().findByText('Crafty')).toBeTruthy();
    } finally { hold.releaseAll(); }
  });

  it('a box reopened after Escape takes no queued press of the box it replaced', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Craftsy' } });
      fireEvent.keyDown(box, { key: 'Enter' });
      fireEvent.keyDown(box, { key: 'Escape' });
      fireEvent.click(win().getByRole('button', { name: 'Rename Hobbies' }));
      await hold.release();
      await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Renamed to Crafts'));
      // The reopened box stays open, holding the saved name, and nothing more was sent.
      expect((win().getByRole('textbox', { name: /^New name for/ }) as HTMLInputElement).value).toBe('Crafts');
      expect(hold.update).toHaveBeenCalledTimes(1);
    } finally { hold.releaseAll(); }
  });

  it('puts the focus on Rename when a queued Enter’s save closes the box that had it', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      expect(document.activeElement).toBe(box);
      fireEvent.change(box, { target: { value: 'Crafty' } });
      fireEvent.keyDown(box, { key: 'Enter' });
      await hold.release();
      expect(await win().findByText('Crafty')).toBeTruthy();
      await waitFor(() => expect(document.activeElement).toBe(win().getByRole('button', { name: 'Rename Crafty' })));
    } finally { hold.releaseAll(); }
  });

  it('says a press is waiting while it is queued behind the rename on its way', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      expect(win().queryByText('Saving the name first…')).toBeNull();
      fireEvent.change(box, { target: { value: 'Crafty' } });
      fireEvent.keyDown(box, { key: 'Enter' });
      expect(win().getByText('Saving the name first…')).toBeTruthy();
      await hold.release();
      expect(await win().findByText('Crafty')).toBeTruthy();
      expect(win().queryByText('Saving the name first…')).toBeNull();
    } finally { hold.releaseAll(); }
  });

  it('a box moved off and edited still sends its newer name when its first rename is refused', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'food and drink');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafts' } });
      fireEvent.blur(box);
      renameTo('Storage unit', 'Lockup');
      await waitFor(() => expect(hold.update).toHaveBeenCalledWith('tr-storage', { name: 'Lockup' }));
      await hold.release();
      await waitFor(() => expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafts' }));
      expect(await win().findByText('Crafts')).toBeTruthy();
    } finally { hold.releaseAll(); }
  });

  it('sends an edited name left while a refused rename was being answered, after the refusal', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'food and drink');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafts' } });
      fireEvent.blur(box);
      await hold.release();
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(2));
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafts' });
      expect(await win().findByText('Crafts')).toBeTruthy();
    } finally { hold.releaseAll(); }
  });

  it('renames another row while one is being answered, and the first row’s leave still goes once its answer comes', async () => {
    const hold = holdFirstRename();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafty' } });
      // A browser leaves the box before the other Rename's click lands.
      fireEvent.blur(box);
      renameTo('Storage unit', 'Lockup');
      await waitFor(() => expect(hold.update).toHaveBeenCalledWith('tr-storage', { name: 'Lockup' }));
      expect(await win().findByText('Lockup')).toBeTruthy();
      await hold.release();
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(3));
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafty' });
      expect(await win().findByText('Crafty')).toBeTruthy();
    } finally { hold.releaseAll(); }
  });

  it('drops a leave queued behind a rename when the window closes before the answer', async () => {
    const hold = holdFirstRename();
    try {
      const qc = await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'Crafts');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.change(box, { target: { value: 'Crafty' } });
      fireEvent.blur(box);
      fireEvent.click(screen.getByRole('button', { name: 'Done' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
      await hold.release();
      // The first rename is saved (its toast shows): a replay would have been sent with it, before the refresh.
      await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Renamed to Crafts'));
      await waitFor(() => expect(qc.isFetching()).toBe(0));
      expect(hold.update).toHaveBeenCalledTimes(1);
    } finally { hold.releaseAll(); }
  });
});

describe('one name, one category (the server’s rule, shown in its words)', () => {
  it('a rename to a used name is refused under the row; the box keeps what was typed and is marked', async () => {
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    const box = renameTo('Hobbies', 'food and drink');
    const alert = await row('Hobbies').findByRole('alert');
    expect(alert.textContent).toBe('There is already a category called Food and drink (in Day to day). Names are used once.');
    expect((win().getByLabelText('New name for Hobbies') as HTMLInputElement).value).toBe('food and drink');
    expect(box.getAttribute('aria-invalid')).toBe('true');
    // Typing again takes the refusal away.
    fireEvent.change(box, { target: { value: 'Food and drinks' } });
    expect(row('Hobbies').queryByRole('alert')).toBeNull();
  });

  /**
   * Holds the trial budget's answers by hand: the categories read that a refusal's refresh makes, and, when asked, the
   * first rename's own answer. Each is released by the test; `releaseAll` (in a `finally`) lets go of both whatever happened.
   */
  function holdRenameAndRefresh(holdAnswer = false) {
    const t = trial();
    const realUpdate = t.updateCategory.bind(t);
    const realList = t.listCategories.bind(t);
    let holdingRefresh = false;
    let releaseRefresh: () => void = () => undefined;
    const refreshGate = new Promise<void>((r) => { releaseRefresh = r; });
    let releaseAnswer: () => void = () => undefined;
    const answerGate = new Promise<void>((r) => { releaseAnswer = r; });
    let refreshAsked = 0;
    const update = vi.spyOn(t, 'updateCategory').mockImplementation(async (...args) => {
      const first = update.mock.calls.length === 1;
      if (first && holdAnswer) await answerGate;
      try { return await realUpdate(...args); } finally { if (first) holdingRefresh = true; }
    });
    vi.spyOn(t, 'listCategories').mockImplementation(async () => {
      if (holdingRefresh) { refreshAsked++; await refreshGate; }
      return realList();
    });
    return {
      update,
      refreshAsked: () => refreshAsked,
      releaseRefresh: () => act(async () => { holdingRefresh = false; releaseRefresh(); await refreshGate; }),
      releaseAnswer: () => act(async () => { releaseAnswer(); await answerGate; }),
      releaseAll: () => { holdingRefresh = false; releaseRefresh(); releaseAnswer(); },
    };
  }
  const REFUSED = 'There is already a category called Food and drink (in Day to day). Names are used once.';

  it('a refused rename is not sent again when its box is left during the refresh, but an edited name left then is', async () => {
    const hold = holdRenameAndRefresh();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'food and drink');
      expect((await row('Hobbies').findByRole('alert')).textContent).toBe(REFUSED);
      await waitFor(() => expect(hold.refreshAsked()).toBeGreaterThan(0));
      // The refresh after the refusal is still held.
      fireEvent.blur(box);
      expect(hold.update).toHaveBeenCalledTimes(1);
      fireEvent.change(box, { target: { value: 'Crafts' } });
      fireEvent.blur(box);
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(2));
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafts' });
      await hold.releaseRefresh();
      expect(await win().findByText('Crafts')).toBeTruthy();
    } finally { hold.releaseAll(); }
  });

  it('a refused rename is not sent again when its box is left after the refresh, but an edited name left then is', async () => {
    const hold = holdRenameAndRefresh();
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'food and drink');
      await row('Hobbies').findByRole('alert');
      await waitFor(() => expect(hold.refreshAsked()).toBeGreaterThan(0));
      await hold.releaseRefresh();
      fireEvent.blur(box);
      expect(hold.update).toHaveBeenCalledTimes(1);
      expect(row('Hobbies').getByRole('alert').textContent).toBe(REFUSED);
      expect(win().getByLabelText('New name for Hobbies')).toBe(box);
      fireEvent.change(box, { target: { value: 'Crafts' } });
      fireEvent.blur(box);
      expect(await win().findByText('Crafts')).toBeTruthy();
      expect(hold.update).toHaveBeenCalledTimes(2);
      expect(hold.update).toHaveBeenLastCalledWith('tr-hobbies', { name: 'Crafts' });
    } finally { hold.releaseAll(); }
  });

  it('a second Enter while a rename is being answered sends nothing, and the refusal shows before the refresh lands', async () => {
    const hold = holdRenameAndRefresh(true);
    try {
      await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
      const box = renameTo('Hobbies', 'food and drink');
      await waitFor(() => expect(hold.update).toHaveBeenCalledTimes(1));
      fireEvent.keyDown(box, { key: 'Enter' });
      expect(hold.update).toHaveBeenCalledTimes(1);
      await hold.releaseAnswer();
      expect((await row('Hobbies').findByRole('alert')).textContent).toBe(REFUSED);
      await waitFor(() => expect(hold.refreshAsked()).toBeGreaterThan(0));
      // The refresh is still held: nothing more was sent, and leaving the box holding the refused name sends nothing.
      fireEvent.blur(box);
      expect(hold.update).toHaveBeenCalledTimes(1);
      await hold.releaseRefresh();
      expect(hold.update).toHaveBeenCalledTimes(1);
    } finally { hold.releaseAll(); }
  });

  it('a new category with a used name is refused under its add box, naming a line item’s place as Group: Category', async () => {
    await categories();
    const box = group('Later').getByLabelText('New category in Later');
    add(box, 'electricity');
    const alert = await group('Later').findByRole('alert');
    expect(alert.textContent).toBe('There is already a category called Electricity (in Bills: Utilities). Names are used once.');
    expect((box as HTMLInputElement).value).toBe('electricity');
  });

  it('says when the category holding the name is hidden', async () => {
    await home().hideCategory('2026-12', 'fuel');
    await categories();
    add(group('Later').getByLabelText('New category in Later'), 'Fuel');
    expect((await group('Later').findByRole('alert')).textContent)
      .toBe('There is already a category called Fuel (in Living). Names are used once. It is hidden.');
  });

  it('lets a category change only the case of its own name', async () => {
    const update = vi.spyOn(trial(), 'updateCategory');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    renameTo('Hobbies', 'HOBBIES');
    expect(await win().findByText('HOBBIES')).toBeTruthy();
    expect(update).toHaveBeenCalledWith('tr-hobbies', { name: 'HOBBIES' });
    expect(win().queryByRole('alert')).toBeNull();
  });
});

describe('Move to', () => {
  const options = () => within(screen.getByRole('listbox', { name: 'Destinations' })).getAllByRole('option');
  const labels = () => options().map((o) => o.getAttribute('data-label'));
  const option = (label: string) => must(options().find((o) => o.getAttribute('data-label') === label));
  const box = (name: string) => screen.getByRole('combobox', { name: `Move ${name} to` });
  function openMove(name: string) {
    choose(name, 'Move to…');
    return box(name);
  }

  it('lists every group and every Group: Category in budget order, leaving out the category itself and the payment group, its place now shown and not choosable', async () => {
    await categories();
    const q = openMove('Fuel');
    expect(document.activeElement).toBe(q);
    expect(screen.getByRole('dialog', { name: 'Move Fuel to' })).toBeTruthy();
    expect(labels()).toEqual([
      'Bills', 'Bills: Utilities', 'Bills: Council rates', 'Bills: Home and car insurance', 'Bills: Streaming', 'Bills: Phones', 'Bills: Car registration',
      'Living', 'Living: Groceries', 'Living: Eating out', 'Living: Household', 'Living: Cleaner',
      'Later', 'Later: Holiday', 'Later: Rainy day', 'Later: Christmas and gifts', 'Later: Monthly buffer',
    ]);
    expect(option('Living').getAttribute('aria-disabled')).toBe('true');
    expect(option('Living').textContent).toContain('here now');
    // The first that can be chosen is highlighted.
    expect(q.getAttribute('aria-activedescendant')).toBe(option('Bills').id);
  });

  // Payment groups keep only payment categories (owner, 21 December 2026), judged from each group's systemKind.
  it('for a payment category, offers no other group: only its own payment group, as here now', async () => {
    await categories();
    openMove('Credit card payment');
    expect(labels()).toEqual(['Cards']);
    expect(option('Cards').getAttribute('aria-disabled')).toBe('true');
  });

  it('for a loan payment category, offers only its own loan payment group', async () => {
    await categories();
    openMove('Home loan repayment');
    expect(labels()).toEqual(['Loans']);
    expect(option('Loans').getAttribute('aria-disabled')).toBe('true');
  });

  it('a payment group has no add box, and an ordinary category stored in one offers no Add a line item', async () => {
    server.api = createFixtureApi({ signedIn: true, oldCategoriesInPaymentGroups: [{ budgetId: FIXTURE_BUDGET_ID, groupId: 'cards', id: 'old-fee', name: 'Card fee' }] });
    await categories();
    for (const name of ['Loans', 'Cards']) expect(group(name).queryByLabelText(`New category in ${name}`)).toBeNull();
    expect(group('Later').getByLabelText('New category in Later')).toBeTruthy();
    fireEvent.click(more('Card fee'));
    const words = within(must(screen.queryByRole('menu'))).getAllByRole('menuitem').map((b) => b.firstElementChild?.textContent);
    expect(words).not.toContain('Add a line item');
    expect(words).toContain('Move to…');
  });

  it('for a line item, leaves out no category but its own, marks the one holding it as here now, and marks hidden ones', async () => {
    await home().hideCategory('2026-12', 'holiday');
    await categories();
    openMove('Electricity');
    expect(labels()).not.toContain('Bills: Electricity');
    expect(option('Bills: Utilities').getAttribute('aria-disabled')).toBe('true');
    expect(option('Bills').getAttribute('aria-disabled')).toBeNull();
    expect(option('Later: Holiday').textContent).toContain('hidden');
  });

  it('for a category holding line items, leaves out the category and its own line items', async () => {
    await categories();
    openMove('Utilities');
    expect(labels()).not.toContain('Bills: Utilities');
    expect(labels().some((l) => l?.includes('Electricity'))).toBe(false);
    expect(option('Bills').getAttribute('aria-disabled')).toBe('true');
  });

  it('filters as you type, highlighting an exact match first, then one starting with the text', async () => {
    await categories();
    const q = openMove('Fuel');
    fireEvent.change(q, { target: { value: 'later' } });
    expect(labels()).toEqual(['Later', 'Later: Holiday', 'Later: Rainy day', 'Later: Christmas and gifts', 'Later: Monthly buffer']);
    expect(q.getAttribute('aria-activedescendant')).toBe(option('Later').id);
    fireEvent.change(q, { target: { value: 'gifts' } });
    expect(labels()).toEqual(['Later: Christmas and gifts']);
    fireEvent.change(q, { target: { value: 'nothing like it' } });
    expect(screen.getByText('Nothing matches.')).toBeTruthy();
  });

  it('a category to another group: sends its new group with no parent, and says where it went', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    const q = openMove('Fuel');
    fireEvent.change(q, { target: { value: 'Later' } });
    fireEvent.keyDown(q, { key: 'Enter' });
    await waitFor(() => expect(update).toHaveBeenCalledWith('fuel', { groupId: 'later', parentId: null }));
    expect(await group('Later').findByText('Fuel')).toBeTruthy();
    expect(screen.queryByRole('listbox', { name: 'Destinations' })).toBeNull();
    expect(await screen.findByText('Fuel is now a category in Later')).toBeTruthy();
  });

  it('a line item out to a group: sends the group and parentId null, so it becomes a category there', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    openMove('Electricity');
    fireEvent.click(option('Living'));
    await waitFor(() => expect(update).toHaveBeenCalledWith('power', { groupId: 'living', parentId: null }));
    await waitFor(() => expect(must(group('Living').getByText('Electricity').closest('li')).classList.contains('child')).toBe(false));
  });

  it('a category under another: sends that category’s group and its id as parent, and it becomes a line item there', async () => {
    const pets = await home().createCategory({ groupId: 'later', name: 'Pets' });
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    const q = openMove('Holiday');
    fireEvent.change(q, { target: { value: 'pets' } });
    fireEvent.keyDown(q, { key: 'Enter' });
    await waitFor(() => expect(update).toHaveBeenCalledWith('holiday', { groupId: 'later', parentId: pets.id }));
    await waitFor(() => expect(must(group('Later').getByText('Holiday').closest('li')).classList.contains('child')).toBe(true));
    expect(await screen.findByText('Holiday is now a line item under Later: Pets')).toBeTruthy();
  });

  it('still offers a destination the server will refuse, and shows its refusal under the row', async () => {
    // An ordinary category stored in the card group from before: the card's payment category beside it is offered.
    server.api = createFixtureApi({ signedIn: true, oldCategoriesInPaymentGroups: [{ budgetId: FIXTURE_BUDGET_ID, groupId: 'cards', id: 'old-fee', name: 'Card fee' }] });
    await categories();
    const q = openMove('Card fee');
    fireEvent.change(q, { target: { value: 'Cards: Credit card payment' } });
    fireEvent.keyDown(q, { key: 'Enter' });
    expect((await row('Card fee').findByRole('alert')).textContent).toBe('Credit card payment is a payment category, so it cannot hold line items.');
    expect(document.activeElement).toBe(more('Card fee'));
  });

  it('refuses a category holding line items under another category, in the server’s words', async () => {
    await home().createCategory({ groupId: 'living', name: 'Pets' });
    await categories();
    const q = openMove('Utilities');
    fireEvent.change(q, { target: { value: 'Living: Pets' } });
    fireEvent.keyDown(q, { key: 'Enter' });
    expect((await row('Utilities').findByRole('alert')).textContent).toBe('Utilities holds line items of its own, so it cannot become a line item.');
  });

  it('moves the highlight with the arrows, and Enter on the place it is now does nothing', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    const q = openMove('Fuel');
    fireEvent.change(q, { target: { value: 'living' } });
    expect(q.getAttribute('aria-activedescendant')).toBe(option('Living').id); // here now, yet the exact match
    fireEvent.keyDown(q, { key: 'Enter' });
    expect(update).not.toHaveBeenCalled();
    fireEvent.keyDown(q, { key: 'ArrowDown' });
    expect(q.getAttribute('aria-activedescendant')).toBe(option('Living: Groceries').id);
    fireEvent.keyDown(q, { key: 'ArrowUp' });
    expect(q.getAttribute('aria-activedescendant')).toBe(option('Living').id);
  });

  it('a held Enter sends nothing', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    const q = openMove('Fuel');
    fireEvent.keyDown(q, { key: 'Enter', repeat: true });
    expect(update).not.toHaveBeenCalled();
    expect(screen.getByRole('listbox', { name: 'Destinations' })).toBeTruthy();
  });

  it('Escape closes the list and gives the row’s ⋯ the focus; the next Escape closes the window', async () => {
    await categories();
    const q = openMove('Fuel');
    const button = more('Fuel');
    expect(screen.getByRole('dialog', { name: 'Move Fuel to' })).toBeTruthy();
    fireEvent.keyDown(q, { key: 'Escape' });
    expect(screen.queryByRole('listbox', { name: 'Destinations' })).toBeNull();
    expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
    expect(document.activeElement).toBe(button);
    fireEvent.keyDown(button, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
  });

  it('Tab closes the list too, and a click elsewhere in the window closes it', async () => {
    await categories();
    let q = openMove('Fuel');
    fireEvent.keyDown(q, { key: 'Tab' });
    expect(screen.queryByRole('listbox', { name: 'Destinations' })).toBeNull();
    q = openMove('Fuel');
    fireEvent.mouseDown(win().getByRole('heading', { name: 'Categories' }));
    await waitFor(() => expect(screen.queryByRole('listbox', { name: 'Destinations' })).toBeNull());
    expect(q.isConnected).toBe(false);
  });
});

describe('Name what is there (a line item under a category with history)', () => {
  const ASK = 'Groceries already has transactions, allocations or a need. Name a line item to hold them.';
  const holdBox = () => win().getByLabelText('Name for what is in Groceries') as HTMLInputElement;
  const living = () => group('Living');
  /** The names under a category in the window, in order. */
  const itemsOf = (name: string) => [...must(must(living().getByText(name).closest('li.mcat')).querySelector('ul')).querySelectorAll('li.mrow.child .mname')]
    .map((x) => x.textContent);
  async function askOnAdd() {
    const qc = await categories();
    choose('Groceries', 'Add a line item');
    add(win().getByLabelText('New line item in Groceries'), 'Fuel card');
    expect(await win().findByText(ASK)).toBeTruthy();
    return qc;
  }
  async function askOnMove() {
    await categories();
    choose('Fuel', 'Move to…');
    const q = screen.getByRole('combobox', { name: 'Move Fuel to' });
    fireEvent.change(q, { target: { value: 'Living: Groceries' } });
    fireEvent.keyDown(q, { key: 'Enter' });
    expect(await row('Fuel').findByText(ASK)).toBeTruthy();
  }

  it('adding: on the server’s code, asks in place of the add box, then sends the add again with the name', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    await askOnAdd();
    expect(create).toHaveBeenCalledWith({ groupId: 'living', parentId: 'groceries', name: 'Fuel card' });
    expect(win().queryByRole('alert')).toBeNull();
    expect(win().queryByLabelText('New line item in Groceries')).toBeNull();
    expect(document.activeElement).toBe(holdBox());
    expect(holdBox().value).toBe('');

    fireEvent.change(holdBox(), { target: { value: 'Weekly shop' } });
    fireEvent.click(win().getByRole('button', { name: 'Name it' }));
    await waitFor(() => expect(create).toHaveBeenLastCalledWith({ groupId: 'living', parentId: 'groceries', name: 'Fuel card', holdExistingAs: 'Weekly shop' }));
    await waitFor(() => expect(itemsOf('Groceries')).toEqual(['Weekly shop', 'Fuel card']));
    expect(win().queryByText(ASK)).toBeNull();
    expect(await screen.findByText('Fuel card added to Groceries')).toBeTruthy();
    // The new category has the old name and its place; it takes line items, so its button is where the focus goes.
    await waitFor(() => expect(document.activeElement).toBe(more('Groceries')));
  });

  it('moving: on the server’s code, asks under the row, then sends the move again with the name', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await askOnMove();
    expect(update).toHaveBeenCalledWith('fuel', { groupId: 'living', parentId: 'groceries' });
    expect(document.activeElement).toBe(holdBox());

    fireEvent.change(holdBox(), { target: { value: 'Weekly shop' } });
    fireEvent.submit(must(holdBox().closest('form')));
    await waitFor(() => expect(update).toHaveBeenLastCalledWith('fuel', { groupId: 'living', parentId: 'groceries', holdExistingAs: 'Weekly shop' }));
    await waitFor(() => expect(itemsOf('Groceries')).toEqual(['Weekly shop', 'Fuel']));
    expect(await screen.findByText('Fuel is now a line item under Living: Groceries')).toBeTruthy();
    // The toast can land before the focus moves on a slow machine (CI, 13 December 2026): wait for it.
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
  });

  it('a refused name shows the server’s words in the same place and keeps the box and what was typed', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    await askOnAdd();
    fireEvent.change(holdBox(), { target: { value: 'Eating out' } });
    fireEvent.submit(must(holdBox().closest('form')));
    const alert = await win().findByRole('alert');
    expect(alert.textContent).toBe('There is already a category called Eating out (in Living). Names are used once.');
    expect(holdBox().value).toBe('Eating out');
    expect(holdBox().getAttribute('aria-invalid')).toBe('true');
    expect(win().getByText(ASK)).toBeTruthy();

    // An empty name goes to the server too, which says so.
    fireEvent.change(holdBox(), { target: { value: '  ' } });
    expect(win().queryByRole('alert')).toBeNull();
    fireEvent.submit(must(holdBox().closest('form')));
    expect((await win().findByRole('alert')).textContent).toBe('A name is required.');
    expect(create).toHaveBeenLastCalledWith(expect.objectContaining({ holdExistingAs: '' }));
    expect(itemsOf('Groceries')).toEqual([]);
  });

  it('Escape puts the add box back with what was typed, sending nothing; the next Escape closes the add box, not the window', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    await askOnAdd();
    fireEvent.change(holdBox(), { target: { value: 'Half typed' } });
    fireEvent.keyDown(holdBox(), { key: 'Escape' });
    expect(win().queryByText(ASK)).toBeNull();
    const box = win().getByLabelText('New line item in Groceries') as HTMLInputElement;
    expect(box.value).toBe('Fuel card');
    expect(document.activeElement).toBe(box);
    expect(create).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(box, { key: 'Escape' });
    expect(win().queryByLabelText('New line item in Groceries')).toBeNull();
    expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
  });

  it('Escape or Cancel after Move to gives its ⋯ the focus back and sends nothing more', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    await askOnMove();
    fireEvent.keyDown(holdBox(), { key: 'Escape' });
    expect(win().queryByText(ASK)).toBeNull();
    expect(document.activeElement).toBe(more('Fuel'));
    await askOnMoveAgain();
    fireEvent.click(win().getByRole('button', { name: 'Cancel' }));
    expect(win().queryByText(ASK)).toBeNull();
    expect(document.activeElement).toBe(more('Fuel'));
    expect(update).toHaveBeenCalledTimes(2);
    expect(update).not.toHaveBeenCalledWith('fuel', expect.objectContaining({ holdExistingAs: expect.anything() }));

    async function askOnMoveAgain() {
      choose('Fuel', 'Move to…');
      const q = screen.getByRole('combobox', { name: 'Move Fuel to' });
      fireEvent.change(q, { target: { value: 'Living: Groceries' } });
      fireEvent.keyDown(q, { key: 'Enter' });
      expect(await row('Fuel').findByText(ASK)).toBeTruthy();
    }
  });

  it('a held Enter sends nothing, and leaving the box sends nothing', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    const qc = await askOnAdd();
    fireEvent.change(holdBox(), { target: { value: 'Weekly shop' } });
    // jsdom never submits a form on a key, so the guard is seen by the key being prevented (no implicit submission).
    expect(fireEvent.keyDown(holdBox(), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(holdBox(), { key: 'Enter' })).toBe(true);
    fireEvent.blur(holdBox());
    // Once nothing is being read (a send would have been refreshed by then), only the first add was sent.
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(create).toHaveBeenCalledTimes(1);
    expect(win().getByText(ASK)).toBeTruthy();
  });

  it('a refusal of another change to the row shows its words while the ask is open', async () => {
    await askOnMove();
    renameTo('Fuel', 'Eating out');
    expect((await row('Fuel').findByText('There is already a category called Eating out (in Living). Names are used once.')).getAttribute('role')).toBe('alert');
    expect(win().getByLabelText('New name for Fuel').getAttribute('aria-invalid')).toBe('true');
  });

  it('when the history has gone by the time the name is sent, sends the request again without the name', async () => {
    const pets = await home().createCategory({ groupId: 'living', name: 'Pets' });
    const create = vi.spyOn(home(), 'createCategory')
      .mockRejectedValueOnce(new ApiError(409, 'Pets already has transactions or allocations, so it cannot hold line items.', null, 'category_has_history'))
      .mockRejectedValueOnce(new ApiError(400, 'Pets has no transactions, allocations or need to hold. Send it without holdExistingAs.', null, 'category_has_no_history'));
    await categories();
    choose('Pets', 'Add a line item');
    add(win().getByLabelText('New line item in Pets'), 'Food');
    const box = await win().findByLabelText('Name for what is in Pets');
    fireEvent.change(box, { target: { value: 'Vet' } });
    fireEvent.submit(must(box.closest('form')));
    await waitFor(() => expect(create).toHaveBeenCalledTimes(3));
    expect(create.mock.calls.map(([body]) => body)).toEqual([
      { groupId: 'living', parentId: pets.id, name: 'Food' },
      { groupId: 'living', parentId: pets.id, name: 'Food', holdExistingAs: 'Vet' },
      { groupId: 'living', parentId: pets.id, name: 'Food' },
    ]);
    await waitFor(() => expect(itemsOf('Pets')).toEqual(['Food']));
    expect(win().queryByRole('alert')).toBeNull();
    expect(win().queryByLabelText('Name for what is in Pets')).toBeNull();
  });

  it('pressing Name it twice in one go sends the name once', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    await askOnAdd();
    fireEvent.change(holdBox(), { target: { value: 'Weekly shop' } });
    await act(async () => {
      fireEvent.click(win().getByRole('button', { name: 'Name it' }));
      fireEvent.click(win().getByRole('button', { name: 'Name it' }));
    });
    await waitFor(() => expect(itemsOf('Groceries')).toEqual(['Weekly shop', 'Fuel card']));
    expect(create.mock.calls.filter(([body]) => body.holdExistingAs !== undefined)).toHaveLength(1);
  });
});

// Owner, 3 December 2026: Hide on a category that holds money this month asks to return it to Unallocated first.
describe('Hide in the window', () => {
  // Every hide a test sent has answered by its end: none is left on its way for the next.
  afterEach(async () => { await waitFor(() => expect(anyHideSending()).toBe(false)); });
  const thisMonth = () => toIsoMonth(today());
  const available = async (id: string) => must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, id)).figures.availableCents;
  const hidden = async (id: string) => must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, id)).isHidden;
  const GO = 'Return to Unallocated, then hide';
  /**
   * A refused hide ends with the money refresh, its last step: once this month's budget has been read again after
   * `updates` (its count when the hide was pressed) and nothing is being read, the window has finished with it.
   */
  const refreshed = async (qc: QueryClient, updates: number) => {
    const state = () => qc.getQueryState(keys.budget(FIXTURE_BUDGET_ID, thisMonth(), 'month', 'now'));
    await waitFor(() => expect((state()?.dataUpdateCount ?? 0) > updates && qc.isFetching() === 0).toBe(true));
  };
  const updatesNow = (qc: QueryClient) => qc.getQueryState(keys.budget(FIXTURE_BUDGET_ID, thisMonth(), 'month', 'now'))?.dataUpdateCount ?? 0;
  /** Makes a category overspent by 10.00 this month, as another device would. */
  const overspend = async (id: string) => {
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, id)).figures;
    await home().setAllocation(thisMonth(), id, f.allocatedCents - f.availableCents - 1000);
  };

  it('asks in the row, with this month’s Available from the server; the press hides it in one write that returns the money', async () => {
    const holds = await available('fuel');
    expect(holds).toBeGreaterThan(0);
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    const update = vi.spyOn(home(), 'updateCategory');
    const move = vi.spyOn(home(), 'moveMoney');
    await categories();
    choose('Fuel', 'Hide');
    const question = await row('Fuel').findByRole('alert');
    expect(question.textContent).toBe(`Fuel holds ${formatMoney(holds)}.`);
    const go = row('Fuel').getByRole('button', { name: GO });
    await waitFor(() => expect(document.activeElement).toBe(go));
    expect(hideSpy).not.toHaveBeenCalled();
    expect(fireEvent.keyDown(go, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(go, { detail: 2 });
    expect(hideSpy).not.toHaveBeenCalled();
    fireEvent.click(go, { detail: 1 });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(`Returned ${formatMoney(holds)} to Unallocated. Fuel hidden`));
    expect(hideSpy).toHaveBeenCalledTimes(1);
    expect(hideSpy).toHaveBeenCalledWith(thisMonth(), 'fuel', 'month', 'now');
    expect(update).not.toHaveBeenCalled();
    expect(move).not.toHaveBeenCalled();
    const show = await win().findByRole('button', { name: 'Show Fuel' });
    await waitFor(() => expect(document.activeElement).toBe(show));
    expect(await available('fuel')).toBe(0);
  });

  it('names what later months hold, from the server', async () => {
    server.api = createFixtureApi({ signedIn: true, laterAllocations: [{ budgetId: FIXTURE_BUDGET_ID, categoryId: 'fuel', month: '2027-01', cents: 12000 }] });
    const holds = await available('fuel');
    await categories();
    choose('Fuel', 'Hide');
    expect((await row('Fuel').findByRole('alert')).textContent)
      .toBe(`Fuel holds ${formatMoney(holds)}. Later months' $120.00 goes back to Unallocated too.`);
    fireEvent.click(row('Fuel').getByRole('button', { name: GO }), { detail: 1 });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(`Returned ${formatMoney(holds)} and $120.00 from later months to Unallocated. Fuel hidden`));
  });

  it('a refused hide hides nothing and shows the server’s words in the question, which follows the newer read', async () => {
    const qc = await categories();
    choose('Fuel', 'Hide');
    const go = await row('Fuel').findByRole('button', { name: GO });
    await overspend('fuel');
    const updates = updatesNow(qc);
    fireEvent.click(go, { detail: 1 });
    // It stays once the window has finished: nothing arriving after it puts the server's words back over it.
    await refreshed(qc, updates);
    expect(row('Fuel').getAllByText('Fuel is overspent by $10.00. Cover it first.')).toHaveLength(2);
    expect(row('Fuel').queryByRole('button', { name: GO })).toBeNull();
    // The button it had is gone: the focus is on what is left of the question.
    expect(document.activeElement).toBe(row('Fuel').getByRole('button', { name: 'Cancel' }));
    expect(await hidden('fuel')).toBe(false);
  });

  it('a newer read that leaves nothing to ask closes the question, with the focus on its ⋯, and nothing is hidden', async () => {
    const qc = await categories();
    choose('Fuel', 'Hide');
    await row('Fuel').findByRole('button', { name: GO });
    const f = must(findCategory((await home().getBudget(thisMonth(), 'month', 'now')).groups, 'fuel')).figures;
    await home().setAllocation(thisMonth(), 'fuel', f.allocatedCents - f.availableCents);
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }); });
    await waitFor(() => expect(row('Fuel').queryByRole('alert')).toBeNull());
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
    expect(await hidden('fuel')).toBe(false);
  });

  it('Cancel and Escape put the row back with the focus on its ⋯; Escape does not close the window', async () => {
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    await categories();
    choose('Fuel', 'Hide');
    fireEvent.click(await row('Fuel').findByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
    choose('Fuel', 'Hide');
    const go = await row('Fuel').findByRole('button', { name: GO });
    expect(fireEvent.keyDown(go, { key: 'Escape' })).toBe(false);
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
    expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('an overspent category is not hidden: the row says to cover it first', async () => {
    const over = await available('eating');
    expect(over).toBeLessThan(0);
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    await categories();
    choose('Eating out', 'Hide');
    expect((await row('Eating out').findByRole('alert')).textContent).toBe(`Eating out is overspent by ${formatMoney(-over)}. Cover it first.`);
    expect(hideSpy).not.toHaveBeenCalled();
  });

  it('a category holding nothing hides at once, in the same one write', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare' });
    const hideSpy = vi.spyOn(home(), 'hideCategory');
    const update = vi.spyOn(home(), 'updateCategory');
    await categories();
    await win().findByRole('button', { name: 'More for Spare' });
    choose('Spare', 'Hide');
    expect(await win().findByRole('button', { name: 'Show Spare' })).toBeTruthy();
    expect(hideSpy).toHaveBeenCalledWith(thisMonth(), spare.id, 'month', 'now');
    expect(update).not.toHaveBeenCalled();
    expect(document.getElementById('toast')?.textContent).toBe('Spare hidden');
  });

  /** Holds the next hide until `release`, then lets it through to the invented server (or refuses it with `refuse`). */
  function holdHide(refuse?: Error) {
    const h = home();
    const original = h.hideCategory.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const spy = vi.spyOn(h, 'hideCategory').mockImplementationOnce(async (...args) => {
      await held;
      if (refuse) throw refuse;
      return original(...args);
    });
    return { spy, release: () => release() };
  }

  it('a hide still on its way for one row neither closes another row’s question nor moves the focus to it', async () => {
    const { spy, release } = holdHide();
    const qc = await categories();
    choose('Fuel', 'Hide');
    fireEvent.click(await row('Fuel').findByRole('button', { name: GO }), { detail: 1 });
    try {
      await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
      choose('Household', 'Hide');
      const goB = await row('Household').findByRole('button', { name: GO });
      await waitFor(() => expect(document.activeElement).toBe(goB));
    } finally {
      release();
    }
    expect(await win().findByRole('button', { name: 'Show Fuel' })).toBeTruthy();
    // Once every refresh after A's hide has landed, B's question still has the focus.
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    const stillB = row('Household').getByRole('button', { name: GO });
    expect(document.activeElement).toBe(stillB);
    // B's own hide is not held up by A's having been sent.
    fireEvent.click(stillB, { detail: 1 });
    expect(await win().findByRole('button', { name: 'Show Household' })).toBeTruthy();
  });

  it('Cancel on the question takes a refusal’s words with it', async () => {
    vi.spyOn(home(), 'hideCategory').mockRejectedValueOnce(new ApiError(409, 'Someone else changed this month. Try again.'));
    await categories();
    choose('Fuel', 'Hide');
    fireEvent.click(await row('Fuel').findByRole('button', { name: GO }), { detail: 1 });
    expect(await row('Fuel').findByText('Someone else changed this month. Try again.')).toBeTruthy();
    expect(row('Fuel').getByRole('button', { name: GO }).getAttribute('aria-disabled')).toBeNull();
    fireEvent.click(row('Fuel').getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
    expect(row('Fuel').queryByRole('alert')).toBeNull();
    expect(await hidden('fuel')).toBe(false);
  });

  it('after a refused hide, the question open on another row is judged again from the window’s new read, and the refused row’s words are a toast', async () => {
    const h = home();
    const { release } = holdHide();
    const qc = await categories();
    const household = await available('household');
    choose('Fuel', 'Hide');
    fireEvent.click(await row('Fuel').findByRole('button', { name: GO }), { detail: 1 });
    let updates = 0;
    try {
      choose('Household', 'Hide');
      expect(await row('Household').findByText(`Household holds ${formatMoney(household)}.`)).toBeTruthy();
      // Elsewhere, before Fuel's hide reaches the server, Fuel is overspent and more is allocated to Household.
      await overspend('fuel');
      const read = (await h.getBudget(thisMonth(), 'month', 'now')).groups;
      await h.setAllocation(thisMonth(), 'household', must(findCategory(read, 'household')).figures.allocatedCents + 500);
      updates = updatesNow(qc);
    } finally {
      release();
    }
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Fuel is overspent by $10.00. Cover it first.'));
    expect(await row('Household').findByText(`Household holds ${formatMoney(household + 500)}.`)).toBeTruthy();
    await refreshed(qc, updates);
    expect(row('Fuel').queryByRole('alert')).toBeNull();
    expect(await hidden('fuel')).toBe(false);
  });

  for (const how of ['Cancel', 'Escape'] as const) {
    it(`${how} closes the question while a sent hide is on its way, saying so; the hide still lands and no question claims the money`, async () => {
      const holds = await available('fuel');
      const { spy, release } = holdHide();
      await categories();
      choose('Fuel', 'Hide');
      const go = await row('Fuel').findByRole('button', { name: GO });
      fireEvent.click(go, { detail: 1 });
      try {
        await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
        await waitFor(() => expect(go.getAttribute('aria-disabled')).toBe('true'));
        if (how === 'Cancel') fireEvent.click(row('Fuel').getByRole('button', { name: 'Cancel' }));
        else expect(fireEvent.keyDown(go, { key: 'Escape' })).toBe(false);
        await waitFor(() => expect(row('Fuel').queryByRole('button', { name: GO })).toBeNull());
        expect(document.getElementById('toast')?.textContent).toBe('Fuel is still being hidden.');
        expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
        await waitFor(() => expect(document.activeElement).toBe(more('Fuel')));
      } finally {
        release();
      }
      expect(await win().findByRole('button', { name: 'Show Fuel' })).toBeTruthy();
      expect(screen.getByRole('dialog', { name: 'Categories' }).querySelector('.acts [role="alert"]')).toBeNull();
      expect(win().queryByRole('button', { name: GO })).toBeNull();
      expect(document.getElementById('toast')?.textContent).toBe(`Returned ${formatMoney(holds)} to Unallocated. Fuel hidden`);
      expect(spy).toHaveBeenCalledTimes(1);
    });
  }

  it('a hide still on its way when the window was closed stops Hide on that row after it is opened again', async () => {
    const { spy, release } = holdHide();
    await categories();
    choose('Fuel', 'Hide');
    fireEvent.click(await row('Fuel').findByRole('button', { name: GO }), { detail: 1 });
    try {
      await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
      fireEvent.click(win().getByRole('button', { name: 'Done' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
      fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
      fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
      await win().findByRole('group', { name: 'Group Bills' });
      const read = vi.spyOn(home(), 'getBudget');
      const reads = read.mock.calls.length;
      expect(document.getElementById('toast')?.textContent).not.toBe('Fuel is still being hidden.');
      choose('Fuel', 'Hide');
      expect(read.mock.calls.length).toBe(reads);
      expect(win().queryByRole('button', { name: GO })).toBeNull();
      await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Fuel is still being hidden.'));
    } finally {
      release();
    }
    expect(await win().findByRole('button', { name: 'Show Fuel' })).toBeTruthy();
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('a read for an earlier press of Hide that lands late never opens a question over a newer one', async () => {
    const h = home();
    const original = h.getBudget.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const qc = await categories();
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    // Fuel's press reads (held); Household's press reads after it and answers first.
    vi.spyOn(h, 'getBudget').mockImplementationOnce(async (...args) => { const answer = await original(...args); await held; return answer; });
    choose('Fuel', 'Hide');
    try {
      choose('Household', 'Hide');
      const goB = await row('Household').findByRole('button', { name: GO });
      await waitFor(() => expect(document.activeElement).toBe(goB));
    } finally {
      release();
    }
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(row('Fuel').queryByRole('button', { name: GO })).toBeNull();
    expect(document.activeElement).toBe(row('Household').getByRole('button', { name: GO }));
  });

  for (const [what, refusal, words] of [
    ['a refusal', new ApiError(409, 'Someone else changed this month. Try again.'), 'Someone else changed this month. Try again.'],
    ['category_overspent', new ApiError(409, 'Fuel is overspent by $10.00. Cover it first.', null, 'category_overspent'), 'Fuel is overspent by $10.00. Cover it first.'],
  ] as const) {
    it(`${what} that lands after the window was closed by Done is a toast`, async () => {
      const { release } = holdHide(refusal);
      await categories();
      choose('Fuel', 'Hide');
      fireEvent.click(await row('Fuel').findByRole('button', { name: GO }), { detail: 1 });
      try {
        fireEvent.click(win().getByRole('button', { name: 'Done' }));
        await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Categories' })).toBeNull());
      } finally {
        release();
      }
      await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(words));
      expect(await hidden('fuel')).toBe(false);
    });
  }

  it('a budget read begun before the window’s hide never lands as current: the hide’s answer shows', async () => {
    const h = home();
    const qc = await categories();
    choose('Fuel', 'Hide');
    const go = await row('Fuel').findByRole('button', { name: GO });
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    const key = keys.budget(FIXTURE_BUDGET_ID, thisMonth(), 'month', 'now');
    const fuelNow = () => findCategory(must(qc.getQueryData<BudgetMonth>(key)).groups, 'fuel');
    expect(fuelNow()?.figures.availableCents).toBeGreaterThan(0);
    // A read of the month begins before the hide (taking the server's answer then) and is held.
    const read = h.getBudget.bind(h);
    let releaseRead: () => void = () => undefined;
    const heldRead = new Promise<void>((r) => { releaseRead = r; });
    vi.spyOn(h, 'getBudget').mockImplementationOnce(async (...args) => { const answer = await read(...args); await heldRead; return answer; });
    try {
      act(() => { void qc.invalidateQueries({ queryKey: key }); });
      await waitFor(() => expect(qc.isFetching()).toBeGreaterThan(0));
      fireEvent.click(go, { detail: 1 });
      // The hide's answer (Fuel at zero, hidden) is what the cache holds.
      await waitFor(() => expect(fuelNow()?.isHidden).toBe(true));
      expect(fuelNow()?.figures.availableCents).toBe(0);
      releaseRead();
      await waitFor(() => expect(qc.isFetching()).toBe(0));
      expect(fuelNow()?.isHidden).toBe(true);
      expect(fuelNow()?.figures.availableCents).toBe(0);
    } finally {
      releaseRead();
    }
    expect(await win().findByRole('button', { name: 'Show Fuel' })).toBeTruthy();
  });
});

describe('the server’s refusals and the rest', () => {
  it('shows a refused delete under its row, in the server’s words', async () => {
    vi.spyOn(trial(), 'deleteCategory').mockRejectedValue(new ApiError(409, 'Hobbies has transactions. Move them to another category first.'));
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    choose('Hobbies', 'Delete…');
    fireEvent.click(win().getByRole('button', { name: 'Yes, delete' }));
    expect((await row('Hobbies').findByRole('alert')).textContent).toBe('Hobbies has transactions. Move them to another category first.');
  });

  it('shows the server’s reason under the row when an open account’s payment category cannot be hidden', async () => {
    await categories();
    choose('Credit card payment', 'Hide');
    const alert = await row('Credit card payment').findByRole('alert');
    expect(alert.textContent).toBe('Credit card payment is the payment category of Credit card. Close the account to hide it.');
    expect(more('Credit card payment')).toBeTruthy();
  });

  it('hides and shows a closed account’s payment category like any other', async () => {
    const card = await home().createAccount({ name: 'Old Wattle card', group: 'credit', openingCents: 0, asAt: '2026-11-01' });
    await home().closeAccount(card.id);
    await categories();
    fireEvent.click(await win().findByRole('button', { name: 'Show Old Wattle card' }));
    // Shown again, its Show is gone and its menu says Hide.
    await waitFor(() => expect(win().queryByRole('button', { name: 'Show Old Wattle card' })).toBeNull());
    choose('Old Wattle card', 'Hide');
    expect(await win().findByRole('button', { name: 'Show Old Wattle card' })).toBeTruthy();
    expect(win().queryByRole('alert')).toBeNull();
  });

  it('lets a member make changes too', async () => {
    server.api = fixtures('member');
    const createGroup = vi.spyOn(home(), 'createCategoryGroup');
    await categories();
    add(win().getByLabelText('New group, such as Bills or Living'), 'Pets');
    await waitFor(() => expect(createGroup).toHaveBeenCalledWith({ name: 'Pets' }));
    expect(await win().findByRole('group', { name: 'Group Pets' })).toBeTruthy();
  });

  it('after switching budget, shows the other budget’s categories and none of the first’s', async () => {
    await categories();
    expect(win().getByText('Council rates')).toBeTruthy();
    fireEvent.click(win().getByRole('button', { name: 'Done' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Trying things out: budget menu' }));
    fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
    expect(await win().findByText('Food and drink')).toBeTruthy();
    expect(win().queryByText('Council rates')).toBeNull();
    expect(win().queryByRole('group', { name: 'Group Bills' })).toBeNull();
  });

  it('a category added in the window shows on the budget page behind it', async () => {
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    add(group('Day to day').getByLabelText('New category in Day to day'), 'Gardening');
    expect(await group('Day to day').findByText('Gardening')).toBeTruthy();
    fireEvent.click(win().getByRole('button', { name: 'Done' }));
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(await within(table).findByText('Gardening')).toBeTruthy();
  });

  it('refreshes everything of this budget that shows category names or figures after a change, and nothing of another', async () => {
    const qc = open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    fireEvent.click(await screen.findByRole('button', { name: 'Trying things out: budget menu' }));
    fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
    await win().findByRole('group', { name: 'Group Day to day' });
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    renameTo('Hobbies', 'Crafts');
    await waitFor(() => expect(refresh).toHaveBeenCalled());
    const keys = refresh.mock.calls.map((c) => c[0]?.queryKey);
    for (const key of keys) expect(key?.slice(0, 2)).toEqual(['b', FIXTURE_SECOND_BUDGET_ID]);
    expect(keys).toEqual(expect.arrayContaining([
      ['b', FIXTURE_SECOND_BUDGET_ID, 'categories'], ['b', FIXTURE_SECOND_BUDGET_ID, 'budget'], ['b', FIXTURE_SECOND_BUDGET_ID, 'register'],
    ]));
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(await within(table).findByText('Crafts')).toBeTruthy();
  });

  it('an empty budget’s page opens the window from Add groups and categories', async () => {
    const fresh = await server.api.createBudget('Fresh start');
    // With Getting started hidden: while it shows, it takes the empty note's place (SPEC 4.38).
    localStorage.setItem(gettingStartedKey(fresh.id), 'hidden');
    open(`/b/${fresh.id}/budget`);
    const opener = await screen.findByRole('button', { name: 'Add groups and categories' });
    expect(opener.getAttribute('aria-haspopup')).toBe('dialog');
    fireEvent.click(opener);
    expect(await screen.findByRole('dialog', { name: 'Categories' })).toBeTruthy();
    expect(win().getByLabelText('New group, such as Bills or Living')).toBeTruthy();
    fireEvent.click(win().getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Add groups and categories' }));
  });
});

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}

describe('the Categories window’s up and down buttons (SPEC 4.32)', () => {
  it('send one write per press with the line items in their new order, and the window shows it', async () => {
    const order = vi.spyOn(home(), 'orderCategories');
    const groups = await home().listCategories();
    const parent = must(groups.flatMap((g) => g.categories.map((c) => ({ g, c }))).find(({ c }) => c.items.length >= 2));
    const [first, second] = [must(parent.c.items[0]), must(parent.c.items[1])];
    await categories();
    const names = () => [...screen.getByRole('dialog', { name: 'Categories' }).querySelectorAll('.mname')].map((n) => n.textContent);
    expect(names().indexOf(first.name)).toBeLessThan(names().indexOf(second.name));

    fireEvent.click(win().getByRole('button', { name: `Move ${second.name} up` }));

    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    const ids = parent.c.items.map((i) => i.id);
    const from = [...ids];
    [ids[0], ids[1]] = [second.id, first.id];
    expect(order).toHaveBeenCalledWith({ groupId: parent.g.id, parentId: parent.c.id, ids, from });
    await waitFor(() => expect(names().indexOf(second.name)).toBeLessThan(names().indexOf(first.name)));
  });

  it('do nothing while an order is on its way, until the categories are read again', async () => {
    const t = trial();
    const real = t.orderCategories.bind(t);
    let release!: () => void;
    const order = vi.spyOn(t, 'orderCategories').mockImplementation(async (body) => {
      await new Promise<void>((r) => { release = r; });
      return real(body);
    });
    const groupOrder = vi.spyOn(t, 'orderCategoryGroups');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    const day = () => group('Day to day');

    fireEvent.click(day().getByRole('button', { name: 'Move Storage unit up' }));
    await waitFor(() => expect(order).toHaveBeenCalledTimes(1));
    try {
      // A press worked out from the list on screen would undo the first move.
      for (const name of ['Move Food and drink down', 'Move Storage unit up', 'Move Gym up']) {
        expect(day().getByRole('button', { name }).getAttribute('aria-disabled')).toBe('true');
        fireEvent.click(day().getByRole('button', { name }));
      }
      fireEvent.click(win().getByRole('button', { name: 'Move group Day to day down' }));
      expect(order).toHaveBeenCalledTimes(1);
      expect(groupOrder).not.toHaveBeenCalled();
    } finally {
      release();
    }
    await waitFor(() => expect(day().getByRole('button', { name: 'Move Food and drink down' }).getAttribute('aria-disabled')).toBeNull());
    expect(order).toHaveBeenCalledWith({ groupId: 'tr-day', parentId: null, ids: ['tr-food', 'tr-storage', 'tr-hobbies', 'tr-locker', 'tr-gym'],
      from: ['tr-food', 'tr-hobbies', 'tr-storage', 'tr-locker', 'tr-gym'] });
  });

  it('at either end are aria-disabled, never disabled, so a move to the top keeps the focus on its button', async () => {
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    const day = () => group('Day to day');
    const first = day().getByRole('button', { name: 'Move Food and drink up' });
    expect(first.getAttribute('aria-disabled')).toBe('true');
    expect(first.hasAttribute('disabled')).toBe(false);
    expect(win().getByRole('button', { name: 'Move group Day to day up' }).getAttribute('aria-disabled')).toBe('true');
    expect(win().getByRole('button', { name: 'Move group Day to day up' }).hasAttribute('disabled')).toBe(false);

    const hobbiesUp = day().getByRole('button', { name: 'Move Hobbies up' });
    hobbiesUp.focus();
    fireEvent.click(hobbiesUp);

    await waitFor(() => expect(day().getByRole('button', { name: 'Move Hobbies up' }).getAttribute('aria-disabled')).toBe('true'));
    expect(document.activeElement).toBe(day().getByRole('button', { name: 'Move Hobbies up' }));
  });

  it('show a refusal under the row in the server’s words and read the categories again', async () => {
    const order = vi.spyOn(trial(), 'orderCategories').mockRejectedValueOnce(
      new ApiError(409, 'Something changed while this order was saving. Try again.', null, 'order_changed'));
    const list = vi.spyOn(trial(), 'listCategories');
    await categories(FIXTURE_SECOND_BUDGET_ID, 'Day to day');
    const reads = list.mock.calls.length;
    fireEvent.click(group('Day to day').getByRole('button', { name: 'Move Hobbies up' }));
    expect((await row('Hobbies').findByRole('alert')).textContent).toBe('Something changed while this order was saving. Try again.');
    expect(order).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(list.mock.calls.length).toBeGreaterThan(reads));
  });

  it('a group’s refusal of the fixture shows the server’s words when the list is not exactly the groups', async () => {
    const day = ['tr-food', 'tr-hobbies', 'tr-storage', 'tr-locker', 'tr-gym'];
    await expect(trial().orderCategoryGroups(['tr-day'], ['tr-day', 'tr-debt'])).rejects.toMatchObject({ status: 409, code: 'order_changed', message: 'Something changed while this order was saving. Try again.' });
    await expect(trial().orderCategories({ groupId: 'tr-day', parentId: null, ids: ['tr-food', 'tr-food'], from: day }))
      .rejects.toMatchObject({ status: 409, code: 'order_changed' });
    await expect(trial().orderCategories({ groupId: 'tr-day', parentId: null, ids: [], from: day })).rejects.toMatchObject({ status: 400 });
    // An order worked out from a stale list moves nothing; one with no list as seen is refused before it is judged.
    await expect(trial().orderCategoryGroups(['tr-debt', 'tr-day'], ['tr-debt', 'tr-day'])).rejects.toMatchObject({ status: 409, code: 'order_changed' });
    await expect(trial().orderCategories({ groupId: 'tr-day', parentId: null, ids: [...day].reverse(), from: [...day].reverse() }))
      .rejects.toMatchObject({ status: 409, code: 'order_changed' });
    await expect(trial().orderCategories({ groupId: 'tr-day', parentId: null, ids: day } as unknown as CategoryOrderRequest)).rejects.toMatchObject({ status: 400 });
  });
});
