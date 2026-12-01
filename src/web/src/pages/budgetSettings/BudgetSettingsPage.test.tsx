import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The whole app runs against the invented server, fresh for each test, so the page sits in its budget frame.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../../api/fixtures');
const { reportBudgetGone } = await import('../../api/budgetGone');
const { App } = await import('../../App');

const { ApiError } = await import('../../api/api');
const { keys } = await import('../../queries');
const { LAST_BUDGET_KEY } = await import('../../budgets/paths');

function Where() {
  const { pathname } = useLocation();
  return <output data-testid="where">{pathname}</output>;
}
const where = () => screen.getByTestId('where').textContent;

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Where /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
/** The fixture server with one method replaced. */
function withMethod(base: Api, name: string, fn: unknown): Api {
  return new Proxy(base, { get: (t, key: string) => (key === name ? fn : (t as unknown as Record<string, unknown>)[key]) });
}
/** matchMedia that answers true for the given queries. */
function widthMatches(...queries: string[]) {
  window.matchMedia = ((query: string) => ({
    matches: queries.includes(query), media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}
const PHONE = ['(max-width: 760px)', '(max-width: 1100px)'];
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const page = () => screen.findByRole('heading', { name: 'Budget settings', level: 1 });
const weekday = () => screen.getByLabelText('Weekday used to count weeks') as HTMLSelectElement;
const paySection = () => within(screen.getByRole('region', { name: 'Income' }));

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Budget settings', () => {
  it('is about the open budget only, inside its frame with the side panel and budget menu', async () => {
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    expect(screen.getByText(/Settings for Trying things out\./)).toBeTruthy();
    expect(within(screen.getByRole('complementary', { name: 'Accounts' })).getByRole('button', { name: 'Trying things out: budget menu' })).toBeTruthy();
  });

  it('shows the weekday weeks are counted by and saves a change to the budget on screen, and to no other', async () => {
    const trial = vi.spyOn(server.api.forBudget(FIXTURE_SECOND_BUDGET_ID), 'updateSettings');
    const home = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateSettings');
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    expect(weekday().value).toBe('thursday');
    fireEvent.change(weekday(), { target: { value: 'monday' } });
    await waitFor(() => expect(trial).toHaveBeenCalledWith({ weekCountWeekday: 'monday' }));
    await waitFor(() => expect(weekday().value).toBe('monday'));
    expect(home).not.toHaveBeenCalled();
    expect((await server.api.listBudgets()).find((b) => b.id === FIXTURE_BUDGET_ID)?.weekCountWeekday).toBe('friday');
  });

  it('lets an administrator rename the budget, and the budget menu shows the new name', async () => {
    const rename = vi.spyOn(server.api, 'renameBudget');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const name = screen.getByLabelText('Name') as HTMLInputElement;
    expect(name.value).toBe('Household');
    fireEvent.change(name, { target: { value: 'Home' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save name' }));
    await waitFor(() => expect(rename).toHaveBeenCalledWith(FIXTURE_BUDGET_ID, 'Home'));
    expect(await screen.findByRole('button', { name: 'Home: budget menu' })).toBeTruthy();
  });

  it('shows a member the name with no rename control, and still lets them change the weekday', async () => {
    server.api = fixtures('member');
    const update = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateSettings');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save name' })).toBeNull();
    expect(screen.getByText('An administrator can rename it.', { exact: false })).toBeTruthy();
    fireEvent.change(weekday(), { target: { value: 'sunday' } });
    await waitFor(() => expect(update).toHaveBeenCalledWith({ weekCountWeekday: 'sunday' }));
  });

  it('manages pay: lists each pay, adds one, edits one and deletes one, all in the budget on screen', async () => {
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const create = vi.spyOn(trial, 'createScheduledItem');
    const update = vi.spyOn(trial, 'updateScheduledItem');
    const remove = vi.spyOn(trial, 'deleteScheduledItem');
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    expect(await paySection().findByText('Casual work')).toBeTruthy();

    fireEvent.click(paySection().getByRole('button', { name: 'Add a pay' }));
    fireEvent.change(paySection().getByLabelText('Who or what pays it'), { target: { value: 'Tutoring' } });
    fireEvent.change(paySection().getByLabelText('Amount each time'), { target: { value: '250' } });
    fireEvent.click(paySection().getByRole('button', { name: 'Add pay' }));
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({ kind: 'pay', name: 'Tutoring', amountCents: 25000 })));
    expect(await paySection().findByText('Tutoring')).toBeTruthy();

    fireEvent.click(paySection().getByRole('button', { name: 'Edit Casual work' }));
    fireEvent.change(paySection().getByLabelText('Who or what pays it'), { target: { value: 'Weekend shifts' } });
    fireEvent.click(paySection().getByRole('button', { name: 'Save pay' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith('si-tr-pay', expect.objectContaining({ name: 'Weekend shifts' })));
    expect(await paySection().findByText('Weekend shifts')).toBeTruthy();

    fireEvent.click(paySection().getByRole('button', { name: 'Delete Weekend shifts' }));
    fireEvent.click(paySection().getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith('si-tr-pay'));
    await waitFor(() => expect(paySection().queryByText('Weekend shifts')).toBeNull());
  });

  it('arriving on #pay, a later weekday change leaves the focus on the weekday, not the Income heading', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings#pay`);
    await waitFor(() => expect(document.activeElement?.id).toBe('pay-title'));
    const update = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateSettings');
    weekday().focus();
    fireEvent.change(weekday(), { target: { value: 'monday' } });
    await waitFor(() => expect(update).toHaveBeenCalled());
    await waitFor(() => expect(weekday().value).toBe('monday'));
    // Give the refetched budget list time to arrive and render.
    await new Promise((r) => setTimeout(r, 100));
    expect(document.activeElement).toBe(weekday());
  });

  it('leaves for / and forgets the budget when it drops out of the budget list', async () => {
    const base = server.api;
    const qc = open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_SECOND_BUDGET_ID);
    const left = (await base.listBudgets()).filter((b) => b.id !== FIXTURE_SECOND_BUDGET_ID);
    server.api = withMethod(base, 'listBudgets', () => Promise.resolve(left));
    void qc.invalidateQueries({ queryKey: keys.budgets });
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
  });

  it('leaves for / when a write is answered budget_not_found', async () => {
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    vi.spyOn(trial, 'updateSettings').mockImplementation(() => {
      reportBudgetGone(FIXTURE_SECOND_BUDGET_ID);
      return Promise.reject(new ApiError(404, 'There is no such budget, or you do not have access to it.', null, 'budget_not_found'));
    });
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    fireEvent.change(weekday(), { target: { value: 'monday' } });
    await waitFor(() => expect(where()).not.toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).not.toBe(FIXTURE_SECOND_BUDGET_ID);
  });

  it('shows the server’s words when a rename is refused', async () => {
    vi.spyOn(server.api, 'renameBudget').mockRejectedValue(new ApiError(409, 'Another budget already has that name.'));
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Trying things out' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save name' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Another budget already has that name.');
  });

  it('shows the server’s words when a weekday change is refused', async () => {
    vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateSettings').mockRejectedValue(new ApiError(400, 'That is not a weekday the server knows.'));
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    fireEvent.change(weekday(), { target: { value: 'monday' } });
    expect((await screen.findByRole('alert')).textContent).toBe('That is not a weekday the server knows.');
  });
});

describe('the order of Budget settings', () => {
  /** The page's section headings, top to bottom, with the first section's two settings in their place. */
  const order = () => Array.from(document.querySelectorAll('.setpane h1, .setpane h2')).map((h) => h.textContent?.trim());

  it('is name, weekday, Categories, Income, Payees, then Import from YNAB last for an administrator', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await waitFor(() => expect(order()).toContain('Payees'));
    expect(order()).toEqual(['Budget settings', 'Name', 'Weekday used to count weeks', 'Categories', 'Income', 'Payees', 'Import from YNAB']);
  });

  it('is the same for a member, with no Import from YNAB', async () => {
    server.api = fixtures('member');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await waitFor(() => expect(order()).toContain('Payees'));
    expect(order()).toEqual(['Budget settings', 'Name', 'Weekday used to count weeks', 'Categories', 'Income', 'Payees']);
  });

  it('has a landmark for each of its top-level sections only, not one for each category group', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await screen.findByRole('group', { name: 'Group Bills' });
    const regions = screen.getAllByRole('region');
    expect(regions.map((r) => r.parentElement?.classList.contains('setpane'))).not.toContain(false);
    expect(regions.map((r) => r.getAttribute('aria-labelledby') && document.getElementById(r.getAttribute('aria-labelledby') ?? '')?.textContent))
      .toEqual(['Budget settings', 'Categories', 'Income', 'Payees', 'Import from YNAB']);
  });

  it('asks for no account on a pay and says under the form that a pay is an estimate (SPEC 4.15)', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    fireEvent.click(await paySection().findByRole('button', { name: 'Add a pay' }));
    expect(paySection().queryByText(/Paid into/)).toBeNull();
    expect(paySection().queryByRole('combobox', { name: /account/i })).toBeNull();
    expect(paySection().getByText('About this much on each date. It shows when money comes in; the real deposit may be more or less, and it never changes what you have to allocate.')).toBeTruthy();
  });

  it('describes Income as each pay and when it arrives, then what it feeds', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const intro = within(screen.getByRole('region', { name: 'Income' })).getByText(/^Each pay and when it arrives\./);
    expect(intro.textContent).toBe('Each pay and when it arrives. It feeds the weeks until pay, the coming-up strip, the Runway and the Plan totals.');
  });

  it('arriving on #pay or #payees waits for the categories above to load before scrolling, so the section is not pushed away', async () => {
    const home = server.api.forBudget(FIXTURE_BUDGET_ID);
    for (const hash of ['pay', 'payees'] as const) {
      let release: () => void = () => undefined;
      const held = new Promise<void>((r) => { release = r; });
      const original = home.listCategories.bind(home);
      const list = vi.spyOn(home, 'listCategories').mockImplementation(async () => { await held; return original(); });
      const scrolled = vi.fn();
      const before = Element.prototype.scrollIntoView;
      Element.prototype.scrollIntoView = scrolled;
      try {
        open(`/b/${FIXTURE_BUDGET_ID}/settings#${hash}`);
        await page();
        await screen.findByRole('region', { name: hash === 'pay' ? 'Income' : 'Payees' });
        // The page is there but the categories are not: nothing has moved yet.
        await new Promise((r) => setTimeout(r, 50));
        expect(scrolled).not.toHaveBeenCalled();
        expect(document.activeElement?.id).not.toBe(`${hash}-title`);
        release();
        await waitFor(() => expect(document.activeElement?.id).toBe(`${hash}-title`));
        expect(scrolled.mock.contexts).toContain(document.activeElement);
      } finally {
        Element.prototype.scrollIntoView = before;
        list.mockRestore();
        cleanup();
      }
    }
  });

  it('arriving on #pay, a later refresh of the categories leaves the focus where the person put it', async () => {
    const qc = open(`/b/${FIXTURE_BUDGET_ID}/settings#pay`);
    await waitFor(() => expect(document.activeElement?.id).toBe('pay-title'));
    weekday().focus();
    await qc.invalidateQueries({ queryKey: keys.categories(FIXTURE_BUDGET_ID) });
    await new Promise((r) => setTimeout(r, 100));
    expect(document.activeElement).toBe(weekday());
  });

  it('arriving on #payees scrolls to the Payees heading and gives it the focus', async () => {
    const scrolled = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrolled;
    try {
      open(`/b/${FIXTURE_BUDGET_ID}/settings#payees`);
      await waitFor(() => expect(document.activeElement?.id).toBe('payees-title'));
      expect(document.activeElement?.textContent).toBe('Payees');
      expect(scrolled.mock.contexts).toContain(document.activeElement);
      expect(document.activeElement?.closest('section')?.id).toBe('payees');
    } finally {
      Element.prototype.scrollIntoView = original;
    }
  });
});

describe('the Categories section', () => {
  const categories = () => within(screen.getByRole('region', { name: 'Categories' }));
  const follows = (a: Node, b: Node) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;

  it('holds the category editor, after the weekday and before Income', async () => {
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    const section = screen.getByRole('region', { name: 'Categories' });
    expect(within(section).getByRole('heading', { name: 'Categories', level: 2 })).toBeTruthy();
    expect(await categories().findByRole('group', { name: 'Group Day to day' })).toBeTruthy();
    expect(categories().getByText('Food and drink')).toBeTruthy();
    expect(categories().getByLabelText('New group, such as Bills or Living')).toBeTruthy();
    expect(follows(weekday(), section)).toBe(true);
    expect(follows(section, screen.getByRole('region', { name: 'Income' }))).toBe(true);
    // It is a section of the page, not a window: nothing to close.
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(categories().queryByRole('button', { name: 'Done' })).toBeNull();
  });

  it('sends each change to a group to the budget on screen, and to no other', async () => {
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const home = server.api.forBudget(FIXTURE_BUDGET_ID);
    const createGroup = vi.spyOn(trial, 'createCategoryGroup');
    const updateGroup = vi.spyOn(trial, 'updateCategoryGroup');
    const homeCreate = vi.spyOn(home, 'createCategoryGroup');
    const homeUpdate = vi.spyOn(home, 'updateCategoryGroup');
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    await categories().findByRole('group', { name: 'Group Day to day' });

    fireEvent.change(categories().getByLabelText('New group, such as Bills or Living'), { target: { value: 'Fun' } });
    fireEvent.click(must(categories().getByLabelText('New group, such as Bills or Living').closest('form')).querySelector('button[type="submit"]') as HTMLButtonElement);
    await waitFor(() => expect(createGroup).toHaveBeenCalledWith({ name: 'Fun' }));
    expect(await categories().findByRole('group', { name: 'Group Fun' })).toBeTruthy();

    fireEvent.click(categories().getByRole('button', { name: 'Rename group Fun' }));
    fireEvent.change(categories().getByLabelText('New name for Fun'), { target: { value: 'Treats' } });
    fireEvent.click(within(categories().getByRole('group', { name: 'Group Fun' })).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateGroup).toHaveBeenCalledWith(expect.any(String), { name: 'Treats' }));
    expect(await categories().findByRole('group', { name: 'Group Treats' })).toBeTruthy();

    fireEvent.click(categories().getByRole('button', { name: 'Move group Day to day down' }));
    await waitFor(() => expect(updateGroup).toHaveBeenCalledWith('tr-day', expect.objectContaining({ sortOrder: expect.any(Number) })));
    expect(homeCreate).not.toHaveBeenCalled();
    expect(homeUpdate).not.toHaveBeenCalled();
  });

  it('sends each change to a category or line item to the budget on screen, and to no other', async () => {
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const home = server.api.forBudget(FIXTURE_BUDGET_ID);
    const create = vi.spyOn(trial, 'createCategory');
    const update = vi.spyOn(trial, 'updateCategory');
    const remove = vi.spyOn(trial, 'deleteCategory');
    const homeCalls = [vi.spyOn(home, 'createCategory'), vi.spyOn(home, 'updateCategory'), vi.spyOn(home, 'deleteCategory')];
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    const day = () => within(categories().getByRole('group', { name: 'Group Day to day' }));
    await categories().findByRole('group', { name: 'Group Day to day' });

    fireEvent.change(day().getByLabelText('New category in Day to day'), { target: { value: 'Books' } });
    fireEvent.click(must(day().getByLabelText('New category in Day to day').closest('form')).querySelector('button[type="submit"]') as HTMLButtonElement);
    await waitFor(() => expect(create).toHaveBeenCalledWith({ groupId: 'tr-day', name: 'Books' }));
    expect(await day().findByText('Books')).toBeTruthy();

    fireEvent.click(day().getByRole('button', { name: 'Rename Books' }));
    fireEvent.change(day().getByLabelText('New name for Books'), { target: { value: 'Reading' } });
    fireEvent.click(day().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith(expect.any(String), { name: 'Reading' }));
    expect(await day().findByText('Reading')).toBeTruthy();

    fireEvent.click(day().getByRole('button', { name: 'Move Food and drink down' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith('tr-food', expect.objectContaining({ sortOrder: expect.any(Number) })));

    fireEvent.click(day().getByRole('button', { name: 'Hide Hobbies' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith('tr-hobbies', { isHidden: true }));
    expect(await day().findByRole('button', { name: 'Show Hobbies' })).toBeTruthy();

    fireEvent.click(day().getByRole('button', { name: 'Add a line item to Reading' }));
    fireEvent.change(day().getByLabelText('New line item in Reading'), { target: { value: 'Magazines' } });
    fireEvent.click(must(day().getByLabelText('New line item in Reading').closest('form')).querySelector('button[type="submit"]') as HTMLButtonElement);
    await waitFor(() => expect(create).toHaveBeenCalledWith({ groupId: 'tr-day', parentId: expect.any(String), name: 'Magazines' }));
    expect(await day().findByText('Magazines')).toBeTruthy();

    fireEvent.click(day().getByRole('button', { name: 'Delete Magazines' }));
    fireEvent.click(day().getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith(expect.any(String)));
    await waitFor(() => expect(day().queryByText('Magazines')).toBeNull());
    for (const spy of homeCalls) expect(spy).not.toHaveBeenCalled();
  });

  it('shows the server’s words when a change is refused', async () => {
    vi.spyOn(server.api.forBudget(FIXTURE_SECOND_BUDGET_ID), 'deleteCategory').mockRejectedValue(new ApiError(409, 'Hobbies has transactions, so it cannot be deleted.'));
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    await categories().findByText('Hobbies');
    fireEvent.click(categories().getByRole('button', { name: 'Delete Hobbies' }));
    fireEvent.click(categories().getByRole('button', { name: 'Yes, delete' }));
    expect((await categories().findByText('Hobbies has transactions, so it cannot be deleted.')).getAttribute('role')).toBe('alert');
  });

  it('shows the server’s reason when an open account’s payment category cannot be hidden', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await categories().findByText('Credit card payment');
    fireEvent.click(categories().getByRole('button', { name: 'Hide Credit card payment' }));
    const alert = await categories().findByText('Credit card payment is the payment category of Credit card. Close the account to hide it.');
    expect(alert.getAttribute('role')).toBe('alert');
    expect(categories().getByRole('button', { name: 'Hide Credit card payment' })).toBeTruthy();
  });

  it('hides and shows a closed account’s payment category like any other', async () => {
    const home = server.api.forBudget(FIXTURE_BUDGET_ID);
    const card = await home.createAccount({ name: 'Old Wattle card', group: 'credit', openingCents: 0, asAt: '2026-11-01' });
    await home.closeAccount(card.id);
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    // Closing hid it; it can be shown again and hidden again.
    fireEvent.click(await categories().findByRole('button', { name: 'Show Old Wattle card' }));
    fireEvent.click(await categories().findByRole('button', { name: 'Hide Old Wattle card' }));
    expect(await categories().findByRole('button', { name: 'Show Old Wattle card' })).toBeTruthy();
    expect(categories().queryByRole('alert')).toBeNull();
  });

  it('arriving on #categories scrolls to its heading and gives it the focus', async () => {
    const scrolled = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrolled;
    try {
      open(`/b/${FIXTURE_BUDGET_ID}/settings#categories`);
      await waitFor(() => expect(document.activeElement?.id).toBe('categories-title'));
      expect(document.activeElement?.textContent).toBe('Categories');
      expect(scrolled.mock.contexts).toContain(document.activeElement);
    } finally {
      Element.prototype.scrollIntoView = original;
    }
  });

  it('lets a member make changes too', async () => {
    server.api = fixtures('member');
    const createGroup = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'createCategoryGroup');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await categories().findByRole('group', { name: 'Group Bills' });
    fireEvent.change(categories().getByLabelText('New group, such as Bills or Living'), { target: { value: 'Pets' } });
    fireEvent.click(must(categories().getByLabelText('New group, such as Bills or Living').closest('form')).querySelector('button[type="submit"]') as HTMLButtonElement);
    await waitFor(() => expect(createGroup).toHaveBeenCalledWith({ name: 'Pets' }));
    expect(await categories().findByRole('group', { name: 'Group Pets' })).toBeTruthy();
  });

  it('after switching budget, shows the other budget’s categories and none of the first’s', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings#categories`);
    await page();
    expect(await categories().findByText('Council rates')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`));
    expect(await categories().findByText('Food and drink')).toBeTruthy();
    expect(categories().queryByText('Council rates')).toBeNull();
    expect(categories().queryByRole('group', { name: 'Group Bills' })).toBeNull();
  });

  it('a category added here shows on the budget page it was reached from', async () => {
    // The budget page's figures are read first, so the change has something to refresh.
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    expect(await within(await screen.findByRole('region', { name: 'Categories' })).findByText('Food and drink')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Trying things out: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Categories' }));
    await page();
    const day = await categories().findByRole('group', { name: 'Group Day to day' });
    fireEvent.change(within(day).getByLabelText('New category in Day to day'), { target: { value: 'Gardening' } });
    fireEvent.click(must(within(day).getByLabelText('New category in Day to day').closest('form')).querySelector('button[type="submit"]') as HTMLButtonElement);
    expect(await within(day).findByText('Gardening')).toBeTruthy();
    fireEvent.click(within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Budget' }));
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`));
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(await within(table).findByText('Gardening')).toBeTruthy();
  });

  it('the budget page of an empty budget links Add groups and categories here, and arriving focuses the section', async () => {
    const fresh = await server.api.createBudget('Fresh start');
    open(`/b/${fresh.id}/budget`);
    const link = await screen.findByRole('link', { name: 'Add groups and categories' });
    expect(screen.getByText(/Nothing to budget yet/)).toBeTruthy();
    fireEvent.click(link);
    await waitFor(() => expect(where()).toBe(`/b/${fresh.id}/settings`));
    await waitFor(() => expect(document.activeElement?.id).toBe('categories-title'));
    expect(screen.getByRole('region', { name: 'Categories' })).toBeTruthy();
  });
});

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}

describe('the budget menu at phone width', () => {
  const original = window.matchMedia;
  beforeEach(() => widthMatches(...PHONE));
  afterEach(() => { window.matchMedia = original; });
  const menus = () => screen.queryAllByRole('button', { name: /budget menu$/ });

  it('is there while an account page is still loading, and there is exactly one once it has loaded', async () => {
    const base = server.api;
    const home = base.forBudget(FIXTURE_BUDGET_ID);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home.listAccounts.bind(home);
    vi.spyOn(home, 'listAccounts').mockImplementation(async () => { await held; return original(); });
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    await waitFor(() => expect(menus()).toHaveLength(1));
    expect(screen.queryByRole('heading', { name: 'Everyday' })).toBeNull();
    release();
    expect(await screen.findByRole('heading', { name: 'Everyday' })).toBeTruthy();
    expect(menus()).toHaveLength(1);
  });

  it('is there on Budget settings when the budget list cannot be read', async () => {
    server.api = withMethod(server.api, 'listBudgets', () => Promise.reject(new ApiError(500, 'The server could not list the budgets.')));
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    expect(await screen.findByText('The server could not list the budgets.')).toBeTruthy();
    expect(menus()).toHaveLength(1);
  });

  it('is there exactly once on the Budget page and on Budget settings once loaded', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Headline figures' });
    expect(menus()).toHaveLength(1);
    cleanup();
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    expect(menus()).toHaveLength(1);
  });
});
