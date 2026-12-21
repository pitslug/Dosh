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
const PHONE = ['(max-width: 760px)'];
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const page = () => screen.findByRole('heading', { name: 'Budget settings', level: 1 });
const weekday = () => screen.getByLabelText('Week counted by') as HTMLSelectElement;

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Budget settings', () => {
  it('is about the open budget only, inside its frame with the side panel and budget menu', async () => {
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    expect(screen.getByText('Settings for Trying things out, for everyone who uses it.')).toBeTruthy();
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

  it('never lands a read of the month begun before a weekday change as current', async () => {
    const { today } = await import('../../clock');
    const { toIsoMonth } = await import('../../dates');
    const month = toIsoMonth(today());
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const real = trial.getBudget.bind(trial);
    // The first read of the month takes the server's answer (weeks counted by Thursday), then is held.
    let reads = 0;
    let release: (() => void) | null = null;
    vi.spyOn(trial, 'getBudget').mockImplementation(async (...args: Parameters<typeof real>) => {
      const answer = await real(...args);
      if (args[0] === month && ++reads === 1) await new Promise<void>((resolve) => { release = resolve; });
      return answer;
    });
    const qc = open(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
    await page();
    await waitFor(() => expect(reads).toBe(1));
    const key = keys.budget(FIXTURE_SECOND_BUDGET_ID, month, 'month', 'now');
    try {
      fireEvent.change(weekday(), { target: { value: 'monday' } });
      // Released only once the refresh has reached the held read.
      await waitFor(() => expect(reads > 1 || qc.getQueryState(key)?.isInvalidated).toBe(true));
    } finally {
      (release as (() => void) | null)?.();
    }
    await waitFor(() => expect(qc.getQueryState(key)?.fetchStatus).toBe('idle'));
    expect(qc.getQueryData<{ weekCountWeekday: string }>(key)?.weekCountWeekday).toBe('monday');
    expect(await screen.findByText(/has \d of them\./)).toBeTruthy();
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
  // A heading's own words, without the words of an i's tip inside it.
  const order = () => Array.from(document.querySelectorAll('.setpane h1, .setpane h2')).map((h) =>
    Array.from(h.childNodes).filter((n) => !(n instanceof Element && n.classList.contains('infotip-pop'))).map((n) => n.textContent).join('').trim());

  it('is name, weekday, monthly buffer, then Bank feed connections, AI assistant and Import from YNAB for an administrator, and nothing else: categories, income and payees are windows now', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await waitFor(() => expect(order()).toContain('Import from YNAB'));
    // Each connection's card is headed by its institutions (docs/SPEC.md 4.18; the household has two).
    await waitFor(() => expect(order()).toContain('Example Bank'));
    expect(order()).toEqual(['Budget settings', 'Name', 'Week counted by', 'Monthly buffer', 'Bank feed connections', 'Example Bank', 'Example Bank', 'AI assistant', 'Import from YNAB']);
    expect(screen.getByText(/, for everyone who uses it\.$/)).toBeTruthy();
    // Deleting a budget stays in Settings.
    expect(screen.queryByRole('button', { name: /Delete/ })).toBeNull();
  });

  it('is the same for a member, with no Import from YNAB', async () => {
    server.api = fixtures('member');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await screen.findByLabelText('Week counted by');
    expect(order()).toEqual(['Budget settings', 'Name', 'Week counted by', 'Monthly buffer']);
  });

  it('has a landmark for each of its top-level sections only', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await waitFor(() => expect(screen.getAllByRole('region')).toHaveLength(4));
    const regions = screen.getAllByRole('region');
    expect(regions.map((r) => r.parentElement?.classList.contains('setpane'))).not.toContain(false);
    expect(regions.map((r) => r.getAttribute('aria-labelledby') && document.getElementById(r.getAttribute('aria-labelledby') ?? '')?.textContent))
      .toEqual(['Budget settings', 'Bank feed connections', 'AI assistant', 'Import from YNAB']);
  });

  it('an old link to a section that became a window simply shows Budget settings, with no window open', async () => {
    for (const hash of ['categories', 'pay', 'payees']) {
      open(`/b/${FIXTURE_BUDGET_ID}/settings#${hash}`);
      await page();
      expect(screen.queryByRole('dialog')).toBeNull();
      expect(document.getElementById(hash)).toBeNull();
      cleanup();
    }
  });
});

describe('the Monthly buffer chooser', () => {
  const chooser = () => screen.findByRole('combobox', { name: 'Monthly buffer' }) as Promise<HTMLSelectElement>;
  const optionTexts = (s: HTMLSelectElement) => Array.from(s.options).map((o) => o.textContent);
  const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);

  it('lists None, the categories that can be the buffer by full name, and Create a new category, with the current one chosen', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare money' });
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(optionTexts(s)).toEqual(['None', 'Living: Spare money', 'Later: Monthly buffer', 'Create a new category…']));
    expect(s.value).toBe('monthly-buffer');
    expect(Array.from(s.options).find((o) => o.textContent === 'Living: Spare money')?.value).toBe(spare.id);
    expect(screen.getByText('Only categories with no Need and no line items can be the buffer.')).toBeTruthy();
  });

  it('keeps what the buffer does behind an i in its heading', async () => {
    const { BUFFER_TEXT } = await import('../../labels');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    await chooser();
    const tip = screen.getByRole('button', { name: 'About the monthly buffer' });
    expect(tip.closest('h2')).toBeTruthy();
    expect(tip.closest('label')).toBeNull();
    const words = document.getElementById(tip.getAttribute('aria-controls') ?? '');
    expect(words?.hidden).toBe(true);
    expect(words?.textContent).toBe(BUFFER_TEXT.chooserNote);
    expect(document.querySelector('p.note')?.textContent).not.toBe(BUFFER_TEXT.chooserNote);
  });

  it('nominates a category with the category PATCH, and the budget page then shows it as the buffer', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare money' });
    const update = vi.spyOn(home(), 'updateCategory');
    const qc = open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(optionTexts(s)).toContain('Living: Spare money'));
    const refreshed = vi.spyOn(qc, 'invalidateQueries');
    fireEvent.change(s, { target: { value: spare.id } });
    await waitFor(() => expect(update).toHaveBeenCalledWith(spare.id, { isMonthlyBuffer: true }));
    await waitFor(() => expect(s.value).toBe(spare.id));
    await waitFor(() => expect(refreshed).toHaveBeenCalledWith({ queryKey: keys.budgetAll(FIXTURE_BUDGET_ID) }));
    expect(refreshed).toHaveBeenCalledWith({ queryKey: keys.categories(FIXTURE_BUDGET_ID) });
    expect((await home().getBudget('2026-12', 'month', 'now')).buffer?.categoryId).toBe(spare.id);
  });

  it('None clears the current one', async () => {
    const update = vi.spyOn(home(), 'updateCategory');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(s.value).toBe('monthly-buffer'));
    fireEvent.change(s, { target: { value: '' } });
    await waitFor(() => expect(update).toHaveBeenCalledWith('monthly-buffer', { isMonthlyBuffer: false }));
    await waitFor(() => expect(s.value).toBe(''));
  });

  it('shows the server’s refusal under the chooser, marked invalid', async () => {
    const spare = await home().createCategory({ groupId: 'living', name: 'Spare money' });
    vi.spyOn(home(), 'updateCategory').mockRejectedValue(new ApiError(409, 'Spare money has a Needed amount. Remove it before making it the monthly buffer: the buffer works out its own.', null, 'buffer_not_allowed'));
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(optionTexts(s)).toContain('Living: Spare money'));
    fireEvent.change(s, { target: { value: spare.id } });
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('Spare money has a Needed amount. Remove it before making it the monthly buffer: the buffer works out its own.');
    expect(s.getAttribute('aria-invalid')).toBe('true');
    expect(s.getAttribute('aria-describedby')).toBe(alert.id);
  });

  it('creates a new category, then nominates it: two calls', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    const update = vi.spyOn(home(), 'updateCategory');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(s.value).toBe('monthly-buffer'));
    fireEvent.change(s, { target: { value: 'new' } });
    const name = await screen.findByRole('textbox', { name: 'Name of the new category' });
    fireEvent.change(name, { target: { value: 'Long months' } });
    fireEvent.change(screen.getByRole('combobox', { name: 'Group' }), { target: { value: 'living' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create and use it' }));
    await waitFor(() => expect(create).toHaveBeenCalledWith({ groupId: 'living', name: 'Long months' }));
    const made = await create.mock.results[0]?.value as { id: string };
    await waitFor(() => expect(update).toHaveBeenCalledWith(made.id, { isMonthlyBuffer: true }));
    await waitFor(() => expect(s.value).toBe(made.id));
  });

  // Payment groups keep only payment categories (owner, 21 December 2026): the new category's Group offers none, and its
  // default is the last group that is not one, even when a payment group comes last.
  it('offers no payment group for the new category, and defaults to the last ordinary group', async () => {
    const ids = (await home().listCategories()).map((g) => g.id);
    const paymentIds = (await home().listCategories()).filter((g) => g.systemKind !== null).map((g) => g.id);
    await home().orderCategoryGroups([...ids.filter((id) => !paymentIds.includes(id)), ...paymentIds], ids);
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(s.value).toBe('monthly-buffer'));
    fireEvent.change(s, { target: { value: 'new' } });
    const group = await screen.findByRole('combobox', { name: 'Group' }) as HTMLSelectElement;
    const offered = [...group.options].map((o) => o.value);
    expect(paymentIds.length).toBeGreaterThan(0);
    for (const id of paymentIds) expect(offered).not.toContain(id);
    expect(group.value).toBe(ids.filter((id) => !paymentIds.includes(id)).at(-1));
  });

  it('keeps the new category and shows the server’s words when nominating it is refused', async () => {
    vi.spyOn(home(), 'updateCategory').mockRejectedValue(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(s.value).toBe('monthly-buffer'));
    fireEvent.change(s, { target: { value: 'new' } });
    fireEvent.change(await screen.findByRole('textbox', { name: 'Name of the new category' }), { target: { value: 'Long months' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create and use it' }));
    expect((await screen.findByRole('alert')).textContent).toBe('This change clashed with another change made at the same time. Nothing was saved; try again.');
    expect((await home().listCategories()).flatMap((g) => g.categories).some((c) => c.name === 'Long months')).toBe(true);
    await waitFor(() => expect(optionTexts(s)).toContain('Later: Long months'));
  });

  it('keeps the new category chosen after a refused nomination, and Try again repeats only the nomination', async () => {
    const create = vi.spyOn(home(), 'createCategory');
    const update = vi.spyOn(home(), 'updateCategory').mockRejectedValueOnce(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(s.value).toBe('monthly-buffer'));
    fireEvent.change(s, { target: { value: 'new' } });
    fireEvent.change(await screen.findByRole('textbox', { name: 'Name of the new category' }), { target: { value: 'Long months' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create and use it' }));
    await screen.findByRole('alert');
    const made = await create.mock.results[0]?.value as { id: string };
    await waitFor(() => expect(s.value).toBe(made.id));
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(update).toHaveBeenCalledTimes(2));
    expect(update).toHaveBeenLastCalledWith(made.id, { isMonthlyBuffer: true });
    expect(create).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
    expect(s.value).toBe(made.id);
  });

  it('lists the category nominated now even when it holds line items, with why it is not in effect, so it can be cleared', async () => {
    const original = home().listCategories.bind(home());
    vi.spyOn(home(), 'listCategories').mockImplementation(async () => (await original()).map((g) => ({
      ...g, categories: g.categories.map((c) => ({ ...c, isMonthlyBuffer: c.id === 'utilities' })),
    })));
    const originalBudget = home().getBudget.bind(home());
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, sc, mode) => ({
      ...(await originalBudget(m, sc, mode)),
      buffer: { categoryId: 'utilities', inEffect: false, notInEffect: 'hasItems', monthCents: null, parts: [], releaseCents: null, releaseSetToCents: null, holdsCents: null, outlook: [], lowestCents: null, lowestMonth: null },
    }));
    const update = vi.spyOn(home(), 'updateCategory');
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await page();
    const s = await chooser();
    await waitFor(() => expect(s.value).toBe('utilities'));
    expect(optionTexts(s)).toContain('Bills: Utilities');
    expect(await screen.findByText('The buffer is not in effect: Utilities holds line items. Choose another in Budget settings.')).toBeTruthy();
    fireEvent.change(s, { target: { value: '' } });
    await waitFor(() => expect(update).toHaveBeenCalledWith('utilities', { isMonthlyBuffer: false }));
  });
});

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
