import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { ApiError, type Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The whole app against the invented server, fresh for each test (SPEC 4.6, "Move"; web client: the budget page).
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);

function open(month = '2026-12', layout: 'list' | 'board' = 'list') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  return openApp(`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`);
}
const figure = (name: RegExp) => screen.findAllByRole('button', { name }).then((all) => all[0] as HTMLElement);
const dialog = () => screen.findByRole('dialog');
const amountBox = (d: HTMLElement) => within(d).getByRole('textbox', { name: 'Amount' }) as HTMLInputElement;
const chooser = (d: HTMLElement) => within(d).getByRole('combobox') as HTMLInputElement;
const optionNames = (d: HTMLElement) => within(d).getAllByRole('option').map((o) => o.getAttribute('data-name'));
const undoButton = () => screen.getByRole('button', { name: 'Undo' });

describe('the move box', () => {
  it('opens from a positive Available as Move, the amount the whole Available, selected, and a list To', async () => {
    open();
    const fig = await figure(/^Move money out of Groceries, \$1,167\.20 available$/);
    fireEvent.click(fig);
    const d = await dialog();
    expect(within(d).getByRole('heading').textContent).toBe('Move');
    expect(d.getAttribute('aria-labelledby')).toBe(within(d).getByRole('heading').id);
    const amount = amountBox(d);
    expect(amount.value).toBe('1167.20');
    expect(document.activeElement).toBe(amount);
    expect([amount.selectionStart, amount.selectionEnd]).toEqual([0, amount.value.length]);
    expect(within(d).getByText('To')).toBeTruthy();
    fireEvent.click(within(d).getByRole('button', { name: 'Cancel' }));
    // Clicking Allocated still types an allocation; it never opens the box.
    fireEvent.click(screen.getAllByRole('button', { name: /^Allocated for Groceries, / })[0] as HTMLElement);
    expect(await screen.findByRole('textbox', { name: /^Allocated for Groceries/ })).toBeTruthy();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('lists Unallocated first, then categories under their groups, line items indented, without itself, parents or hidden ones', async () => {
    await home().hideCategory('2026-12', 'holiday');
    open();
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    const names = optionNames(d);
    expect(names[0]).toBe('Unallocated');
    expect(names).toContain('Fuel');
    expect(names).toContain('Electricity');
    expect(names).not.toContain('Groceries');
    expect(names).not.toContain('Utilities');
    expect(names).not.toContain('Holiday');
    const list = within(d).getByRole('listbox');
    expect(within(list).getByText('Bills').closest('[role="presentation"]')).toBeTruthy();
    expect(within(list).getByRole('option', { name: /^Electricity/ }).className).toContain('item');
    // Each shows its Available as the server gave it.
    expect(within(list).getByRole('option', { name: /^Fuel/ }).textContent).toContain('$185.85');
    // Typing filters.
    fireEvent.change(chooser(d), { target: { value: 'gas' } });
    expect(optionNames(d)).toEqual(['Gas']);
  });

  it('moves to the chosen category with Enter, in the month on screen, as one undo step with plain words', async () => {
    open();
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    fireEvent.change(amountBox(d), { target: { value: '20' } });
    fireEvent.keyDown(amountBox(d), { key: 'Enter' });
    expect(document.activeElement).toBe(chooser(d));
    fireEvent.change(chooser(d), { target: { value: 'fuel' } });
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(spy).toHaveBeenCalledWith('2026-12', { fromCategoryId: 'groceries', toCategoryId: 'fuel', amountCents: 2000 }, 'month', 'now');
    await waitFor(() => expect(undoButton().title).toBe('Undo moved $20.00 from Groceries to Fuel in December (Ctrl+Z)'));
    await figure(/^Move money out of Groceries, \$1,147\.20 available$/);
    fireEvent.click(undoButton());
    await figure(/^Move money out of Groceries, \$1,167\.20 available$/);
  });

  it('opens from an overspent Available as Cover, the amount the overspend, and covers it from Unallocated in one choice', async () => {
    open();
    const fig = await figure(/^Cover Eating out, overspent by \$45\.50$/);
    fireEvent.click(fig);
    const d = await dialog();
    expect(within(d).getByRole('heading').textContent).toBe('Cover');
    expect(amountBox(d).value).toBe('45.50');
    expect(within(d).getByText('From')).toBeTruthy();
    fireEvent.click(within(d).getByRole('button', { name: 'Cover' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(() => expect(undoButton().title).toBe('Undo moved $45.50 from Unallocated to Eating out in December (Ctrl+Z)'));
    await figure(/^Move money out of Eating out, \$0\.00 available$/);
  });

  it('fills in what the category chosen is overspent by, goes back when another is chosen, and leaves a typed amount alone', async () => {
    open();
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    fireEvent.change(chooser(d), { target: { value: 'eating' } });
    expect(amountBox(d).value).toBe('45.50');
    fireEvent.change(chooser(d), { target: { value: 'fuel' } });
    expect(amountBox(d).value).toBe('1167.20');
    fireEvent.change(chooser(d), { target: { value: '' } });
    expect(amountBox(d).value).toBe('1167.20'); // Unallocated, the first
    fireEvent.click(within(d).getByRole('option', { name: /^Eating out/ }));
    expect(amountBox(d).value).toBe('45.50');
    // A sum starts from the figure it was typed over, whatever is chosen after.
    fireEvent.change(amountBox(d), { target: { value: '+10' } });
    fireEvent.change(chooser(d), { target: { value: 'fuel' } });
    expect(amountBox(d).value).toBe('+10');
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', { fromCategoryId: 'groceries', toCategoryId: 'fuel', amountCents: 5550 }, 'month', 'now'));
  });

  it('lets a sum go on from the figure it was begun over, until the box is emptied', async () => {
    open();
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    const put = (value: string) => fireEvent.change(amountBox(d), { target: { value } });
    put('+1');
    fireEvent.change(chooser(d), { target: { value: 'eating' } });
    put('+10');
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(spy.mock.calls.at(-1)?.[1].amountCents).toBe(117720));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    fireEvent.click(await figure(/^Move money out of Eating out/)); // covered now, and more
    const again = await dialog();
    fireEvent.change(amountBox(again), { target: { value: '20' } });
    fireEvent.change(amountBox(again), { target: { value: '' } });
    fireEvent.change(chooser(again), { target: { value: 'groceries' } }); // left $10.00 overspent
    expect(amountBox(again).value).toBe('');
    fireEvent.change(amountBox(again), { target: { value: '+5' } });
    fireEvent.keyDown(chooser(again), { key: 'Enter' });
    await waitFor(() => expect(spy.mock.calls.at(-1)?.[1].amountCents).toBe(1500));
  });

  it('fills in nothing for Unallocated, however far below zero', async () => {
    await home().setAllocation('2026-12', 'holiday', 10_000_000);
    open();
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    expect(within(d).getByRole('option', { name: /^Unallocated/ }).textContent).toMatch(/−\$/);
    expect(amountBox(d).value).toBe('1167.20');
  });

  it('keeps the overspend of the category itself when it covers from another that is overspent', async () => {
    await home().setAllocation('2026-12', 'fuel', -100000);
    open();
    fireEvent.click(await figure(/^Cover Eating out/));
    const d = await dialog();
    fireEvent.change(chooser(d), { target: { value: 'fuel' } });
    expect(within(d).getByRole('option', { name: /^Fuel/ }).textContent).toMatch(/^Fuel−\$/);
    expect(amountBox(d).value).toBe('45.50');
  });

  it('opens from a zero Available as Move, and refuses an amount that is not more than zero in the box', async () => {
    open();
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Move money out of Phones, \$0\.00 available$/));
    const d = await dialog();
    expect(amountBox(d).value).toBe('0.00');
    fireEvent.click(within(d).getByRole('button', { name: 'Move' }));
    expect(within(d).getByRole('alert').textContent).toBe('Enter an amount more than zero.');
    fireEvent.change(amountBox(d), { target: { value: 'abc' } });
    fireEvent.click(within(d).getByRole('button', { name: 'Move' }));
    expect(within(d).getByRole('alert').textContent).toBe('Enter an amount more than zero.');
    expect(spy).not.toHaveBeenCalled();
  });

  it('posts to the month on screen when it is an earlier month', async () => {
    open('2026-11');
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Cover Eating out/));
    const d = await dialog();
    fireEvent.keyDown(amountBox(d), { key: 'Enter' });
    fireEvent.keyDown(chooser(d), { key: 'ArrowDown' });
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(spy).toHaveBeenCalled());
    expect(spy.mock.calls[0]?.[0]).toBe('2026-11');
    expect(spy.mock.calls[0]?.[1]).toMatchObject({ toCategoryId: 'eating', amountCents: 4550 });
    expect(spy.mock.calls[0]?.[1].fromCategoryId).not.toBeNull();
  });

  it('shows a refusal in the box in the server\'s words and stays open', async () => {
    open();
    vi.spyOn(home(), 'moveMoney').mockRejectedValue(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    fireEvent.keyDown(amountBox(d), { key: 'Enter' });
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(within(d).getByRole('alert').textContent).toBe('This change clashed with another change made at the same time. Nothing was saved; try again.'));
    expect(screen.getByRole('dialog')).toBe(d);
  });

  it('closes on Escape and on a click outside, putting focus back on the figure', async () => {
    open();
    const fig = await figure(/^Move money out of Groceries/);
    fireEvent.click(fig);
    fireEvent.keyDown(amountBox(await dialog()), { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(fig);
    fireEvent.click(fig);
    await dialog();
    fireEvent.mouseDown(document.body);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('ignores a held Enter: repeats neither advance, send nor reopen, and a fresh press then sends', async () => {
    open();
    const spy = vi.spyOn(home(), 'moveMoney');
    const fig = await figure(/^Move money out of Groceries/);
    fireEvent.click(fig);
    const d = await dialog();
    fireEvent.keyDown(amountBox(d), { key: 'Enter', repeat: true });
    expect(document.activeElement).toBe(amountBox(d));
    chooser(d).focus();
    fireEvent.keyDown(chooser(d), { key: 'Enter', repeat: true });
    // A repeat on a button is held back before it can click.
    expect(fireEvent.keyDown(within(d).getByRole('button', { name: 'Move' }), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(within(d).getByRole('button', { name: 'Move' }), { key: ' ', repeat: true })).toBe(false);
    expect(spy).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBe(d);
    // Nor may a repeat on the figure itself open or close the box.
    expect(fireEvent.keyDown(fig, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
  });

  it('sends one move for two clicks on Move made at once', async () => {
    open();
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    const move = within(d).getByRole('button', { name: 'Move' });
    act(() => { fireEvent.click(move); fireEvent.click(move); });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('closes when the month on screen changes', async () => {
    open();
    fireEvent.click(await figure(/^Move money out of Groceries/));
    await dialog();
    fireEvent.click(screen.getByRole('button', { name: 'Previous month' }));
    // Once November has loaded and can be written to, the box from December must not come back.
    await screen.findByText('November 2026');
    await figure(/^Move money out of Groceries/);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('reads the category from the figures on screen, so an allocation saved by the same click shows in the amount', async () => {
    open();
    fireEvent.click((await screen.findAllByRole('button', { name: /^Allocated for Groceries, / }))[0] as HTMLElement);
    const editor = await screen.findByRole('textbox', { name: /^Allocated for Groceries/ });
    fireEvent.change(editor, { target: { value: '1000' } });
    // The click on Available first takes focus from the allocation box, which saves it.
    fireEvent.blur(editor);
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    // 1,167.20 available less the 600.00 taken back.
    await waitFor(() => expect(amountBox(d).value).toBe('567.20'));
    expect(within(d).getByRole('heading').textContent).toBe('Move');
  });

  it('keeps Move or Cover as it opened when a refresh takes Available across zero, so what was typed keeps its direction', async () => {
    const qc = open();
    const spy = vi.spyOn(home(), 'moveMoney');
    fireEvent.click(await figure(/^Move money out of Groceries, \$1,167\.20 available$/));
    const d = await dialog();
    fireEvent.change(amountBox(d), { target: { value: '20' } });
    fireEvent.change(chooser(d), { target: { value: 'fuel' } });
    // Elsewhere, Groceries is taken below zero; the page reads it again with the box open.
    await home().setAllocation('2026-12', 'groceries', -500_000, 'month', 'now');
    await act(() => qc.invalidateQueries());
    await figure(/^Cover Groceries, overspent by /);
    expect(screen.getByRole('dialog')).toBe(d);
    expect(within(d).getByRole('heading').textContent).toBe('Move');
    expect(within(d).getByText('To')).toBeTruthy();
    expect(within(d).queryByText('From')).toBeNull();
    expect(amountBox(d).value).toBe('20');
    fireEvent.keyDown(chooser(d), { key: 'Enter' });
    await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
    expect(spy.mock.calls[0]?.[1]).toEqual({ fromCategoryId: 'groceries', toCategoryId: 'fuel', amountCents: 2000 });
  });

  it('treats a category whose line items are all hidden as a parent: no move from it, none to it, no allocation box', async () => {
    for (const id of ['power', 'gas', 'water', 'internet']) await home().hideCategory('2026-12', id);
    open();
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    expect(optionNames(d)).not.toContain('Utilities');
    expect(screen.queryAllByRole('button', { name: /^(Move money out of|Cover) Utilities/ })).toHaveLength(0);
    expect(screen.queryAllByRole('button', { name: /^Allocated for Utilities/ })).toHaveLength(0);
  });

  it('keeps Tab inside the box', async () => {
    open();
    fireEvent.click(await figure(/^Move money out of Groceries/));
    const d = await dialog();
    const cancel = within(d).getByRole('button', { name: 'Cancel' });
    cancel.focus();
    fireEvent.keyDown(cancel, { key: 'Tab' });
    expect(document.activeElement).toBe(amountBox(d));
    fireEvent.keyDown(amountBox(d), { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(cancel);
  });

  it('opens from the Available figure in the category panel too, and parents that only total their line items offer none', async () => {
    open();
    fireEvent.click(await screen.findByRole('row', { name: /^Groceries/ }));
    const panel = await screen.findByRole('complementary', { name: 'About Groceries' });
    const inPanel = (await within(panel).findAllByRole('button', { name: /^(Move money out of|Cover) / }))[0] as HTMLElement;
    fireEvent.click(inPanel);
    await dialog();
    expect(screen.queryAllByRole('button', { name: /^(Move money out of|Cover) Utilities/ })).toHaveLength(0);
  });
});

describe('the move box styles', () => {
  it('never change a column width or row height: the figure is a pill drawn as before, the box floats above the page', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const files = [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`];
    const rules = files.map((file) => {
      const css = fs.readFileSync(file, 'utf8');
      const rule = (selector: string) => {
        const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        const found = css.match(new RegExp(`(?:^|[\\s}])${escaped} \\{([^}]*)\\}`, 'm'));
        expect(found, `${selector} in ${file}`).not.toBeNull();
        return (found as RegExpMatchArray)[1];
      };
      return { pill: rule('button.pill'), box: rule('.move-box') };
    });
    for (const { pill, box } of rules) {
      // A button drawn exactly as the span it replaces: no border, the cell's own font and line height.
      expect(pill).toContain('border: 0;');
      expect(pill).toContain('font: inherit;');
      expect(pill).toContain('font-weight: 600;');
      expect(pill).toContain('margin: 0;');
      // The box takes no space in the table: it floats over the page.
      expect(box).toContain('position: fixed;');
    }
    expect(rules[0]).toEqual(rules[1]);
  });
});
