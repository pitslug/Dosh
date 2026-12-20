import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The register's own lists (owner, 1 December 2026; mockups/register.html): Payee and Category open one accessible list
// instead of the browser's, with section headings, filtering as you type, Up and Down, Enter or a click to choose, and
// Escape to close it. Categories read in full ("Group: Category"). The whole app against the invented server.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(account = 'everyday') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLTableRowElement;
const clickTwice = async (name: RegExp) => { const row = await rowOf(name); fireEvent.click(row); fireEvent.click(row); };
/** Opens the add row once the register and the categories have arrived (a row's category reads in full only then). */
const addRow = async () => { await waitFor(() => expect(document.querySelector('td[title="Living: Fuel"]')).toBeTruthy()); fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ })); };
const key = (el: HTMLElement, k: string, init: KeyboardEventInit = {}) => fireEvent.keyDown(el, { key: k, ...init });
/** The list a box controls, while it is open. */
const listOf = (box: HTMLElement) => {
  const id = box.getAttribute('aria-controls');
  const list = id ? document.getElementById(id) : null;
  if (!list) throw new Error('no list open');
  return list;
};
/** What the open list shows, in order: headings as "# name", sub-headings as "- name", options as their text. */
const shown = (box: HTMLElement) => [...listOf(box).querySelectorAll('.phead, .psub, .pnote, [role="option"]')].map((el) =>
  el.classList.contains('phead') ? `# ${el.textContent}` : el.classList.contains('psub') ? `- ${el.textContent}` : el.classList.contains('pnote') ? `! ${el.textContent}`
    : (el.querySelector('span')?.textContent ?? ''));
const highlighted = (box: HTMLElement) => {
  const id = box.getAttribute('aria-activedescendant');
  return id ? document.getElementById(id)?.querySelector('span')?.textContent ?? null : null;
};

describe('the Payee box', () => {
  it('is a combobox that opens its own list on focus, with payments and transfers, then payees', async () => {
    open();
    await addRow();
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    expect(payee.tagName).toBe('INPUT');
    expect(payee.getAttribute('list')).toBeNull();
    await waitFor(() => expect(payee.getAttribute('aria-expanded')).toBe('true'));
    const list = listOf(payee);
    expect(list.getAttribute('role')).toBe('listbox');
    expect(document.activeElement).toBe(payee);
    await waitFor(() => expect(shown(payee)).toContain('Harvest Lane Grocer'));
    const items = shown(payee);
    expect(items.slice(0, 6)).toEqual(['# Payments and transfers', 'Payment: Credit card', 'Payment: Home loan', 'Transfer: Bills account', 'Transfer: Offset', 'Transfer: Super, Alex']);
    expect(items).toContain('# Payees');
    expect(items.indexOf('# Payees')).toBeGreaterThan(items.indexOf('Transfer: Home, valuation'));
    // Every option is in a group named by its heading.
    const group = within(list).getAllByRole('group')[0];
    expect(group?.getAttribute('aria-labelledby')).toBeTruthy();
    expect(document.getElementById(group?.getAttribute('aria-labelledby') ?? '')?.textContent).toBe('Payments and transfers');
  });

  it('filters as you type, highlights the first answer, and offers to add a name that matches none', async () => {
    open();
    await addRow();
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    fireEvent.change(payee, { target: { value: 'grocer' } });
    await waitFor(() => expect(shown(payee)).toEqual(['# Payees', 'Harvest Lane Grocer', 'Add "grocer"']));
    expect(highlighted(payee)).toBe('Harvest Lane Grocer');
    fireEvent.change(payee, { target: { value: 'Payment: Nowhere' } });
    await waitFor(() => expect(shown(payee)).toEqual(['! No account by that name']));
    expect(payee.getAttribute('aria-activedescendant')).toBeNull();
    fireEvent.change(payee, { target: { value: 'Harvest Lane Grocer' } });
    await waitFor(() => expect(shown(payee)).toEqual(['# Payees', 'Harvest Lane Grocer']));
  });

  it('moves with Up and Down, chooses with Enter, closes with Escape and opens again with Down', async () => {
    open();
    await addRow();
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    fireEvent.change(payee, { target: { value: 'pay' } });
    await waitFor(() => expect(highlighted(payee)).toBe('Payment: Credit card'));
    key(payee, 'ArrowDown');
    expect(highlighted(payee)).toBe('Payment: Home loan');
    key(payee, 'ArrowUp');
    key(payee, 'ArrowUp');
    expect(highlighted(payee)).toBe('Payment: Credit card');
    key(payee, 'ArrowDown');
    key(payee, 'Enter');
    expect((payee as HTMLInputElement).value).toBe('Payment: Home loan');
    expect(payee.getAttribute('aria-expanded')).toBe('false');
    // The row is still open: Enter in the list only chose.
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
    key(payee, 'ArrowDown');
    expect(payee.getAttribute('aria-expanded')).toBe('true');
    expect(highlighted(payee)).toBe('Payment: Home loan');
    key(payee, 'Escape');
    expect(payee.getAttribute('aria-expanded')).toBe('false');
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
    // A second Escape cancels the row.
    key(payee, 'Escape');
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Save' })).toBeNull());
  });

  it('chooses with a click and keeps the focus in the box', async () => {
    open();
    await addRow();
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    fireEvent.change(payee, { target: { value: 'bills' } });
    const option = await within(listOf(payee)).findByRole('option', { name: 'Transfer: Bills account' });
    const down = fireEvent.mouseDown(option);
    expect(down).toBe(false);
    fireEvent.click(option);
    expect((payee as HTMLInputElement).value).toBe('Transfer: Bills account');
    expect(payee.getAttribute('aria-expanded')).toBe('false');
  });

  it('closes when the focus leaves it and when the register really scrolls', async () => {
    open();
    await addRow();
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    await waitFor(() => expect(payee.getAttribute('aria-expanded')).toBe('true'));
    act(() => payee.blur());
    expect(payee.getAttribute('aria-expanded')).toBe('false');
    act(() => payee.focus());
    expect(payee.getAttribute('aria-expanded')).toBe('true');
    // Scrolls while the list is opening (the page laying itself out) are not the person scrolling.
    await new Promise((r) => setTimeout(r, 50));
    fireEvent.scroll(document.querySelector('.reg .scroll') as HTMLElement);
    expect(payee.getAttribute('aria-expanded')).toBe('false');
  });

  it('highlights an exact name, then a name starting with what was typed, before an earlier answer containing it', async () => {
    for (const name of ['Home Hardware', 'Fruit']) await home().createTransaction({ accountId: 'everyday', date: '2026-12-01', amountCents: -100, payeeName: name, categoryId: 'groceries' });
    open();
    await addRow();
    const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
    fireEvent.change(payee, { target: { value: 'home' } });
    await waitFor(() => expect(shown(payee)).toContain('Home Hardware'));
    expect(shown(payee)).toContain('Payment: Home loan');
    expect(highlighted(payee)).toBe('Home Hardware');
    fireEvent.change(payee, { target: { value: 'fruit' } });
    await waitFor(() => expect(shown(payee)).toContain('Fruit'));
    expect(shown(payee)).toContain('Corner Fruit Shop');
    expect(highlighted(payee)).toBe('Fruit');
    // An exact category name, typed without its group, is the Category list's highlight.
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.change(category, { target: { value: 'gas' } });
    expect(highlighted(category)).toBe('Gas');
  });

  it('Ctrl+Enter with the list open takes the highlighted answer, then saves', async () => {
    open();
    await addRow();
    fireEvent.change(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), { target: { value: '7.25' } });
    fireEvent.change(screen.getByRole('combobox', { name: /^Category, new transaction/ }), { target: { value: 'Living: Groceries' } });
    const payee = screen.getByRole('combobox', { name: /^Payee, new transaction/ });
    act(() => payee.focus());
    fireEvent.change(payee, { target: { value: 'cor' } });
    await waitFor(() => expect(highlighted(payee)).toBe('Corner Fruit Shop'));
    key(payee, 'Enter', { ctrlKey: true });
    await waitFor(async () => {
      const saved = (await home().getRegister('everyday', {})).transactions.filter((t) => t.amountCents === -725);
      expect(saved.map((t) => t.payeeName)).toEqual(['Corner Fruit Shop']);
    });
    expect((await home().searchPayees('cor')).map((p) => p.name)).not.toContain('cor');
  });

  it('Ctrl+Enter on Add takes the new name, then saves', async () => {
    open();
    await addRow();
    fireEvent.change(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), { target: { value: '8.40' } });
    fireEvent.change(screen.getByRole('combobox', { name: /^Category, new transaction/ }), { target: { value: 'Living: Groceries' } });
    const payee = screen.getByRole('combobox', { name: /^Payee, new transaction/ });
    act(() => payee.focus());
    fireEvent.change(payee, { target: { value: 'Brand New Stall' } });
    await waitFor(() => expect(highlighted(payee)).toBe('Add "Brand New Stall"'));
    key(payee, 'Enter', { ctrlKey: true });
    await waitFor(async () => {
      const saved = (await home().getRegister('everyday', {})).transactions.filter((t) => t.amountCents === -840);
      expect(saved.map((t) => t.payeeName)).toEqual(['Brand New Stall']);
    });
  });

  it('on a stored transfer says a new name cannot be added', async () => {
    open();
    await clickTwice(/^Select Transfer to Offset/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    fireEvent.change(payee, { target: { value: 'Somebody new' } });
    await waitFor(() => expect(shown(payee)).toContain('! A transfer keeps an account as its payee'));
  });
});

describe('the Category box', () => {
  it('lists Income with Unallocated, then each group with its categories, line items under their category, then Split', async () => {
    open();
    await addRow();
    const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.focus(category);
    const items = shown(category);
    expect(items.slice(0, 3)).toEqual(['# Income', 'Unallocated', '# Bills']);
    expect(items.slice(3, 9)).toEqual(['- Utilities', 'Electricity', 'Gas', 'Water', 'Internet', 'Council rates']);
    expect(items).toContain('# Living');
    expect(items[items.length - 1]).toBe('Split');
    expect(items).not.toContain('Utilities');
    // Line items are indented under a heading that cannot be chosen.
    const gas = within(listOf(category)).getByRole('option', { name: 'Gas' });
    expect(gas.className).toContain('in1');
    expect(within(listOf(category)).queryByRole('option', { name: 'Utilities' })).toBeNull();
  });

  it('holds the full name: choosing Gas puts "Bills: Utilities: Gas" in the box, and typing matches the full name', async () => {
    open();
    await addRow();
    const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.change(category, { target: { value: 'living: gr' } });
    // Split stays pinned beneath the list whatever is typed (owner, 2 December 2026).
    expect(shown(category)).toEqual(['# Living', 'Groceries', 'Split']);
    key(category, 'Enter');
    expect((category as HTMLInputElement).value).toBe('Living: Groceries');
    fireEvent.change(category, { target: { value: 'utilities: g' } });
    fireEvent.click(within(listOf(category)).getByRole('option', { name: 'Gas' }));
    expect((category as HTMLInputElement).value).toBe('Bills: Utilities: Gas');
    // A payment category keeps its own name.
    fireEvent.change(category, { target: { value: 'home loan' } });
    expect(shown(category)).toEqual(['# Loans and cards', 'Home loan repayment', 'Split']);
  });

  it('saves the category the full name names', async () => {
    open();
    await addRow();
    fireEvent.change(await screen.findByRole('combobox', { name: /^Payee, new transaction/ }), { target: { value: 'Seaside Deli' } });
    fireEvent.change(screen.getByRole('combobox', { name: /^Category, new transaction/ }), { target: { value: 'Living: Groceries' } });
    fireEvent.change(screen.getByRole('textbox', { name: /^Amount out, new transaction/ }), { target: { value: '12.50' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(async () => {
      const t = (await home().getRegister('everyday', {})).transactions.find((x) => x.payeeName === 'Seaside Deli');
      expect(t?.categoryId).toBe('groceries');
    });
  });

  it('shows a stored row\'s own hidden category as "Name (hidden)", for that row only', async () => {
    await home().updateCategory('fuel', { isHidden: true });
    open();
    await clickTwice(/^Select Coastline Fuel/);
    const category = await screen.findByRole('combobox', { name: /^Category, Coastline Fuel/ });
    await waitFor(() => expect((category as HTMLInputElement).value).toBe('Living: Fuel (hidden)'));
    fireEvent.focus(category);
    expect(shown(category)).toContain('Fuel (hidden)');
  });

  it('offers a split line leaf categories only: no Income, no Split', async () => {
    open();
    await addRow();
    const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.change(category, { target: { value: 'Split' } });
    const line = await screen.findByRole('combobox', { name: 'Category, line 2' });
    fireEvent.focus(line);
    const items = shown(line);
    expect(items[0]).toBe('# Bills');
    expect(items).not.toContain('Unallocated');
    expect(items).not.toContain('Split');
    fireEvent.change(line, { target: { value: 'eating' } });
    key(line, 'Enter');
    expect((line as HTMLInputElement).value).toBe('Living: Eating out');
  });
});

describe('the register', () => {
  it('shows categories in full in the Category column, a split\'s lines too', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    await waitFor(() => expect(fuel.cells[4]?.textContent).toBe('Living: Fuel')); // the row draws before the categories arrive
    expect(fuel.cells[4]?.title).toBe('Living: Fuel');
    const pay = await rowOf(/^Select Pay, Alex/);
    expect(pay.cells[4]?.textContent).toBe('Unallocated');
    const split = await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/);
    expect(split.cells[4]?.textContent).toBe('Split');
    // A line's category is in the Category column, its Payee cell empty (owner, 2 December 2026).
    const line = split.nextElementSibling as HTMLTableRowElement;
    expect(line.cells[4]?.textContent).toBe('Living: Groceries');
    expect(line.cells[3]?.textContent).toBe('');
  });

  it('the quick category pick and the bulk bar name categories in full', async () => {
    open();
    const pick = await screen.findByRole('combobox', { name: 'Category for Harvest Lane Grocer' });
    await waitFor(() => expect([...pick.querySelectorAll('option')].map((o) => o.textContent)).toContain('Bills: Utilities: Gas')); // the row draws before the categories arrive
    fireEvent.change(pick, { target: { value: 'groceries' } });
    expect(await screen.findByText('Harvest Lane Grocer is now Living: Groceries')).toBeTruthy();
  });

  it('search matches a category\'s group', async () => {
    open();
    const fuel = await rowOf(/^Select Coastline Fuel/);
    await waitFor(() => expect(fuel.cells[4]?.textContent).toBe('Living: Fuel'));
    fireEvent.change(screen.getByRole('searchbox', { name: /Search/ }), { target: { value: 'living: fu' } });
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: /^Select Corner Fruit Shop/ })).toBeNull());
    expect(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ })).toBeTruthy();
  });
});
