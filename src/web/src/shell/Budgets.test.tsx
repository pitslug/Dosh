import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// The whole app runs against the invented server, fresh for each test, which reports a vanished budget as the real
// client does.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { ApiError } = await import('../api/api');
const { App } = await import('../App');
const { LAST_BUDGET_KEY } = await import('../budgets/paths');
const { NO_BUDGET_TEXT } = await import('./OpenBudget');
const { keys } = await import('../queries');

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}
const where = () => screen.getByTestId('where').textContent;

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}>
        <App />
        <Where />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const cached = (qc: QueryClient, budgetId: string) => qc.getQueryCache().findAll({ queryKey: keys.b(budgetId) }).length;

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('opening a budget', () => {
  it('sends / to the last-opened budget while the list still has it', async () => {
    localStorage.setItem(LAST_BUDGET_KEY, FIXTURE_SECOND_BUDGET_ID);
    open('/');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`));
    expect(await screen.findByText('Food and drink', { selector: 'b, td *, td' })).toBeTruthy();
  });

  it('sends /budget, keeping its month, to the first budget by name when the last-opened one is gone', async () => {
    localStorage.setItem(LAST_BUDGET_KEY, 'deleted-long-ago');
    open('/budget?month=2027-01');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2027-01`));
  });

  it('remembers the budget opened as last-budget', async () => {
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts`);
    await waitFor(() => expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_SECOND_BUDGET_ID));
  });
});

describe('switching budgets', () => {
  it('goes to the same page of the other budget and shows nothing from the first, not even while it loads', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
    const table = await screen.findByRole('region', { name: 'Categories' });
    expect(within(table).getByText('Council rates')).toBeTruthy();
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget?month=2026-12`);
    // The second budget has not answered yet: its page is loading, and no household figure or name is on screen.
    expect(screen.queryByText('Council rates')).toBeNull();
    expect(screen.queryByText('Everyday')).toBeNull();
    const next = await screen.findByRole('region', { name: 'Categories' });
    expect(within(next).getByText('Food and drink')).toBeTruthy();
    expect(within(next).queryByText('Groceries')).toBeNull();
    expect(screen.getByRole('button', { name: 'Trying things out: budget menu' })).toBeTruthy();
    const accounts = screen.getByRole('complementary', { name: 'Accounts' });
    expect(within(accounts).getByText('Spending')).toBeTruthy();
    expect(within(accounts).queryByText('Everyday')).toBeNull();
  });

  it('goes from an account to the other budget’s Budget page', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
  });

  it('goes from Budget settings to the other budget’s Budget settings', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`);
  });
});

/** The budget menu's items, by group: its group names, then each group's links. */
async function openMenu(budgetName: string) {
  fireEvent.click(await screen.findByRole('button', { name: `${budgetName}: budget menu` }));
  const button = screen.getByRole('button', { name: `${budgetName}: budget menu` });
  const menu = must(document.getElementById(must(button.getAttribute('aria-controls'))));
  return {
    menu,
    groups: within(menu).queryAllByRole('group').map((g) => g.getAttribute('aria-labelledby') && document.getElementById(g.getAttribute('aria-labelledby') ?? '')?.textContent),
    /** Its items in order: links to pages, and the buttons that open a window. */
    links: [...menu.querySelectorAll('a, button')].map((a) => a.textContent),
  };
}
function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}

describe('the budget menu', () => {
  it('sits at the top of the side panel, above Accounts, and opens with this budget, the others, then New budget for an administrator', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const panel = await screen.findByRole('complementary', { name: 'Accounts' });
    const button = await within(panel).findByRole('button', { name: 'Household: budget menu' });
    expect(button.getAttribute('aria-expanded')).toBe('false');
    // Above the Accounts heading.
    expect(button.compareDocumentPosition(within(panel).getByRole('heading', { name: 'Accounts' })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    const { groups, links } = await openMenu('Household');
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(groups).toEqual(['This budget', 'Switch to']);
    expect(links).toEqual(['Budget settings', 'Accounts', 'Categories', 'Income', 'Payees', 'Getting started', 'Trying things out', 'New budget']);
    // The first item has the focus; Escape closes the menu and gives it back to the button.
    expect(document.activeElement?.textContent).toBe('Budget settings');
    fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
    expect(screen.queryByRole('link', { name: 'Budget settings' })).toBeNull();
    expect(document.activeElement).toBe(button);
  });

  it('for a member with one budget, has this budget’s items only: no Switch to and no New budget', async () => {
    server.api = fixtures('member');
    open('/');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    const { groups, links } = await openMenu('Household');
    expect(groups).toEqual(['This budget']);
    expect(links).toEqual(['Budget settings', 'Accounts', 'Categories', 'Income', 'Payees', 'Getting started']);
  });

  it('for a member who can see several budgets, lists the others to switch to, still with no New budget', async () => {
    const member = fixtures('member');
    const all = await fixtures('admin').listBudgets();
    server.api = new Proxy(member, { get: (t, key: string) => (key === 'listBudgets' ? () => Promise.resolve(all) : (t as unknown as Record<string, unknown>)[key]) });
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const { groups, links } = await openMenu('Household');
    expect(groups).toEqual(['This budget', 'Switch to']);
    expect(links).toEqual(['Budget settings', 'Accounts', 'Categories', 'Income', 'Payees', 'Getting started', 'Trying things out']);
  });

  it('for an administrator with one budget, has no Switch to but keeps New budget', async () => {
    await server.api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out', currentPassword: 'right' });
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const { groups, links } = await openMenu('Household');
    expect(groups).toEqual(['This budget']);
    expect(links).toEqual(['Budget settings', 'Accounts', 'Categories', 'Income', 'Payees', 'Getting started', 'New budget']);
  });

  it('is on account pages too, and not on Settings, where Budget still goes back to the last-opened budget', async () => {
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts`);
    const panel = await screen.findByRole('complementary', { name: 'Accounts' });
    expect(await within(panel).findByRole('button', { name: 'Trying things out: budget menu' })).toBeTruthy();
    fireEvent.click(screen.getByRole('link', { name: 'Settings' }));
    await screen.findByRole('navigation', { name: 'Settings sections' });
    expect(screen.queryByRole('button', { name: /budget menu/ })).toBeNull();
    expect(within(screen.getByRole('banner')).queryByText('Trying things out')).toBeNull();
    fireEvent.click(screen.getByRole('link', { name: 'Budget' }));
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`));
  });

  it('closes when the focus leaves it, and on a click outside it', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const { menu } = await openMenu('Household');
    const last = must(within(menu).getAllByRole('link').at(-1));
    // Tabbing on from the last item takes the focus out of the menu.
    fireEvent.blur(last, { relatedTarget: screen.getByRole('link', { name: 'Settings' }) });
    await waitFor(() => expect(screen.queryByRole('link', { name: 'Budget settings' })).toBeNull());
    await openMenu('Household');
    // The budget page may still be loading when the menu opens: wait for the headline rather than assume it is drawn.
    fireEvent.mouseDown(await screen.findByRole('region', { name: 'Headline figures' }));
    await waitFor(() => expect(screen.queryByRole('link', { name: 'Budget settings' })).toBeNull());
  });

  it('stays open when the focus goes nowhere, as it does in Safari when an item or the menu’s heading is pressed', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const { menu } = await openMenu('Household');
    fireEvent.blur(must(within(menu).getAllByRole('link')[0]), { relatedTarget: null });
    expect(screen.getByRole('button', { name: 'Income' })).toBeTruthy();
  });

  it('follows an item pressed with the mouse, even when pressing it takes the focus away first', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const { menu } = await openMenu('Household');
    const income = within(menu).getByRole('button', { name: 'Income' });
    fireEvent.mouseDown(income);
    // Safari moves the focus off the focused first item without giving it to the pressed one.
    fireEvent.blur(must(within(menu).getAllByRole('link')[0]), { relatedTarget: null });
    fireEvent.click(income);
    expect(await screen.findByRole('dialog', { name: 'Income' })).toBeTruthy();
  });

  it('stays open while the focus moves between its own items', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const { menu } = await openMenu('Household');
    const [first, second] = within(menu).getAllByRole('link');
    fireEvent.blur(must(first), { relatedTarget: must(second) });
    expect(screen.getByRole('link', { name: 'Budget settings' })).toBeTruthy();
  });

  it('on Budget settings, the top bar marks neither Budget nor Accounts as the current page', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/settings`);
    await screen.findByRole('heading', { name: 'Budget settings', level: 1 });
    const nav = screen.getByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'Budget' }).getAttribute('aria-current')).toBeNull();
    expect(within(nav).getByRole('link', { name: 'Accounts' }).getAttribute('aria-current')).toBeNull();
  });

  it('goes to Budget settings, opens Income over the page, and for New budget goes to Settings with the create form open', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await openMenu('Household');
    fireEvent.click(screen.getByRole('link', { name: 'Budget settings' }));
    expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/settings`);
    expect(await screen.findByRole('heading', { name: 'Budget settings', level: 1 })).toBeTruthy();
    await openMenu('Household');
    fireEvent.click(screen.getByRole('button', { name: 'Income' }));
    await waitFor(() => expect(document.activeElement?.textContent).toBe('Income'));
    expect(document.activeElement?.id).toBe('win-title');
    expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/settings`);
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await openMenu('Household');
    fireEvent.click(screen.getByRole('link', { name: 'New budget' }));
    await waitFor(() => expect(where()).toBe('/settings?section=budget'));
    expect(await screen.findByRole('heading', { name: 'New budget' })).toBeTruthy();
    expect(screen.getByLabelText('Name')).toBeTruthy();
  });

  it('opens Categories, Payees and Income as windows over the page it is on, for an administrator and a member, leaving the address alone', async () => {
    for (const viewer of ['admin', 'member'] as const) {
      server.api = fixtures(viewer);
      for (const [url, name] of [[`/b/${FIXTURE_BUDGET_ID}/budget`, 'Categories'], [`/b/${FIXTURE_BUDGET_ID}/settings`, 'Payees'], [`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`, 'Income']] as const) {
        open(url);
        await openMenu('Household');
        const item = screen.getByRole('button', { name });
        expect(item.getAttribute('aria-haspopup')).toBe('dialog');
        fireEvent.click(item);
        const win = await screen.findByRole('dialog', { name });
        await waitFor(() => expect(document.activeElement?.id).toBe('win-title'));
        expect(document.activeElement?.textContent).toBe(name);
        expect(win.contains(document.activeElement)).toBe(true);
        expect(where()).toBe(url);
        cleanup();
      }
    }
  });
});

/** matchMedia that answers true for the given queries. */
function widthMatches(...queries: string[]) {
  window.matchMedia = ((query: string) => ({
    matches: queries.includes(query), media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined, addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as unknown as typeof window.matchMedia;
}

describe('the budget menu: in the panel, and at the top of the page only on a phone', () => {
  const original = window.matchMedia;
  afterEach(() => { window.matchMedia = original; });

  it('on a phone, sits at the top of the page, above the headline, and not in the side panel', async () => {
    widthMatches('(max-width: 760px)');
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    const headline = await screen.findByRole('region', { name: 'Headline figures' });
    const buttons = await screen.findAllByRole('button', { name: 'Household: budget menu' });
    expect(buttons).toHaveLength(1);
    const button = must(buttons[0]);
    expect(within(await screen.findByRole('complementary', { name: 'Accounts' })).queryByRole('button', { name: /budget menu/ })).toBeNull();
    expect(button.compareDocumentPosition(headline) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    const { links } = await openMenu('Household');
    expect(links).toContain('Budget settings');
  });

  it('on an account page at phone width too', async () => {
    widthMatches('(max-width: 760px)');
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    expect(await screen.findByRole('heading', { name: 'Everyday' })).toBeTruthy();
    const button = await screen.findByRole('button', { name: 'Household: budget menu' });
    expect(button.closest('.budgetbar')).not.toBeNull();
  });

  it('at 1100 px and below the panel stays beside the page: the budget menu is in the panel on the budget page and on an account page', async () => {
    widthMatches('(max-width: 1100px)');
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Headline figures' });
    expect((await screen.findByRole('button', { name: 'Household: budget menu' })).closest('.budgetbar')).toBeNull();
    expect(within(await screen.findByRole('complementary', { name: 'Accounts' })).getByRole('button', { name: 'Household: budget menu' })).toBeTruthy();
    cleanup();
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    await screen.findByRole('heading', { name: 'Everyday' });
    expect((await screen.findByRole('button', { name: 'Household: budget menu' })).closest('.budgetbar')).toBeNull();
  });

  it('on a register the accounts panel is capped by a plain content minimum; on the budget page by the table and the category panel too', async () => {
    const was = window.innerWidth;
    Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: 960 });
    try {
      localStorage.setItem('accounts-panel-width', '420');
      open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
      await screen.findByRole('heading', { name: 'Everyday' });
      // 960 - 40 - 16 - 600: nothing is kept back for a category panel that is not there.
      expect((document.querySelector('main.shell') as HTMLElement).style.getPropertyValue('--panel-w')).toBe('304px');
      cleanup();
      open(`/b/${FIXTURE_BUDGET_ID}/budget`);
      await screen.findByRole('region', { name: 'Headline figures' });
      expect((document.querySelector('main.shell') as HTMLElement).style.getPropertyValue('--panel-w')).toBe('192px');
      // What was stored is kept as it was.
      expect(localStorage.getItem('accounts-panel-width')).toBe('420');
    } finally {
      Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: was });
      localStorage.removeItem('accounts-panel-width');
    }
  });

  it('takes the stored panel width into the layout as --panel-w, and ignores an invalid stored one', async () => {
    Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: 1800 });
    localStorage.setItem('accounts-panel-width', '333');
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`);
    await screen.findByRole('heading', { name: 'Everyday' });
    expect((document.querySelector('main.shell') as HTMLElement).style.getPropertyValue('--panel-w')).toBe('333px');
    cleanup();
    localStorage.setItem('accounts-panel-width', '5');
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Headline figures' });
    expect((document.querySelector('main.shell') as HTMLElement).style.getPropertyValue('--panel-w')).toBe('');
    localStorage.removeItem('accounts-panel-width');
  });
});

describe('collapsed category groups across budgets', () => {
  it('folding a group in one budget leaves every group of the other budget unfolded, and it is still folded on coming back', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
    fireEvent.click(await screen.findByRole('button', { name: 'Hide categories in Bills' }));
    expect(await screen.findByRole('button', { name: 'Show categories in Bills' })).toBeTruthy();
    await openMenu('Household');
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    const other = await screen.findByRole('region', { name: 'Categories' });
    await waitFor(() => expect(within(other).getAllByRole('button', { name: /^Hide categories in / }).length).toBeGreaterThan(0));
    expect(within(other).queryAllByRole('button', { name: /^Show categories in / })).toHaveLength(0);
    await openMenu('Trying things out');
    fireEvent.click(screen.getByRole('link', { name: 'Household' }));
    expect(await screen.findByRole('button', { name: 'Show categories in Bills' })).toBeTruthy();
  });
});

describe('the headline’s pay', () => {
  it('has no Pay button; with a pay it shows the next pay and no Set up pay', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
    const headline = await screen.findByRole('region', { name: 'Headline figures' });
    expect(within(headline).getByText('Next pay')).toBeTruthy();
    expect(within(headline).queryByRole('button', { name: /^Pay$|Set up pay/ })).toBeNull();
    expect(within(headline).queryByRole('link', { name: 'Set up pay' })).toBeNull();
  });

  it('keeps saying Next pay, not Income, under the menu’s new name for the section', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
    const headline = await screen.findByRole('region', { name: 'Headline figures' });
    expect(within(headline).getByText('Next pay')).toBeTruthy();
    expect(within(headline).queryByText(/Income/)).toBeNull();
  });

  it('with no pay, shows Set up pay where the figure would be, opening the Income window over the page', async () => {
    const trial = server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    for (const p of (await trial.listScheduledItems()).filter((i) => i.kind === 'pay')) await trial.deleteScheduledItem(p.id);
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    const headline = await screen.findByRole('region', { name: 'Headline figures' });
    const opener = await within(headline).findByRole('button', { name: 'Set up pay' });
    expect(within(headline).getByText('None set')).toBeTruthy();
    expect(within(headline).queryByRole('button', { name: /^Pay$/ })).toBeNull();
    expect(opener.getAttribute('aria-haspopup')).toBe('dialog');
    fireEvent.click(opener);
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    await waitFor(() => expect(document.activeElement?.id).toBe('win-title'));
    expect(document.activeElement?.textContent).toBe('Income');
  });
});

describe('a budget that is gone', () => {
  it('drops its cache, forgets it as last-opened and leaves for / when it answers budget_not_found', async () => {
    const qc = open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    await screen.findByText('Food and drink', { selector: 'b, td *, td' });
    expect(cached(qc, FIXTURE_SECOND_BUDGET_ID)).toBeGreaterThan(0);
    // Another administrator deletes it; the next refresh of the page is refused.
    await server.api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out', currentPassword: 'right' });
    void qc.invalidateQueries({ queryKey: keys.b(FIXTURE_SECOND_BUDGET_ID) });
    // Through / to the budget that is left.
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    await waitFor(() => expect(cached(qc, FIXTURE_SECOND_BUDGET_ID)).toBe(0));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
    expect(cached(qc, FIXTURE_BUDGET_ID)).toBeGreaterThan(0);
  });

  it('treats an address naming a budget the person cannot see the same way', async () => {
    server.api = fixtures('member');
    localStorage.setItem(LAST_BUDGET_KEY, FIXTURE_SECOND_BUDGET_ID);
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
  });

  it('keeps the page and the cache for an ordinary missing account', async () => {
    const qc = open(`/b/${FIXTURE_BUDGET_ID}/accounts/no-such-account`);
    expect((await screen.findByRole('alert')).textContent).toBe('There is no such account.');
    expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/no-such-account`);
    // And a 404 from the server for a missing row is not a vanished budget either.
    await expect(server.api.forBudget(FIXTURE_BUDGET_ID).deleteValuation('no-such-valuation')).rejects.toMatchObject({ status: 404, code: null });
    expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/no-such-account`);
    expect(cached(qc, FIXTURE_BUDGET_ID)).toBeGreaterThan(0);
  });
});

describe('someone with no budget', () => {
  it('as a member, is told to ask an administrator, with Settings and Sign out still there', async () => {
    const member = fixtures('member');
    server.api = new Proxy(member, { get: (t, key: string) => (key === 'listBudgets' ? () => Promise.resolve([]) : (t as unknown as Record<string, unknown>)[key]) });
    open('/');
    expect(await screen.findByText(NO_BUDGET_TEXT)).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Settings' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeTruthy();
    expect(NO_BUDGET_TEXT).toBe('You have not been given a budget yet. Ask an administrator.');
    expect(screen.queryByText(/in the bar above/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Create' })).toBeNull();
  });

  it('as an administrator, is offered Create a budget, which opens the new budget', async () => {
    for (const [id, name] of [[FIXTURE_BUDGET_ID, 'Household'], [FIXTURE_SECOND_BUDGET_ID, 'Trying things out']] as const) {
      await server.api.deleteBudget(id, { confirmName: name, currentPassword: 'right' });
    }
    const create = vi.spyOn(server.api, 'createBudget');
    open('/accounts');
    expect(await screen.findByRole('heading', { name: 'Create a budget' })).toBeTruthy();
    expect(screen.getByText('There are no budgets yet. Name the first one.')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Name of the budget'), { target: { value: 'Fresh start' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(where()).toMatch(/^\/b\/[^/]+\/budget$/));
    expect(create).toHaveBeenCalledWith('Fresh start');
    expect(await screen.findByRole('button', { name: 'Fresh start: budget menu' })).toBeTruthy();
  });
});

/** The fixture server, until `state.gone`: then no budget is listed and every budget route answers budget_not_found. */
function vanishing(base: Api) {
  const state = { gone: false };
  const refuse = (budgetId: string) => new Proxy({}, {
    get: (_t, k) => (k === 'budgetId' ? budgetId : () => {
      reportBudgetGone(budgetId);
      return Promise.reject(new ApiError(404, 'There is no such budget, or you do not have access to it.', null, 'budget_not_found'));
    }),
  });
  const api = new Proxy(base, {
    get: (t, key: string) => {
      if (state.gone && key === 'listBudgets') return () => Promise.resolve([]);
      if (state.gone && key === 'forBudget') return refuse;
      return (t as unknown as Record<string, unknown>)[key];
    },
  });
  return { api, state };
}

describe('a vanished budget is forgotten', () => {
  it('leaves a member whose only budget went on the no-budget page, with no budget remembered', async () => {
    const { api, state } = vanishing(fixtures('member'));
    server.api = api;
    const qc = open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
    state.gone = true;
    void qc.invalidateQueries();
    expect(await screen.findByText(NO_BUDGET_TEXT)).toBeTruthy();
    expect(where()).toBe('/');
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBeNull();
  });

  // Settings no longer reads any one budget's figures (the weekday moved to Budget settings), so a budget deleted
  // elsewhere leaves it when the list is read again, and Budget then opens one that is still there.
  it('drops a budget deleted elsewhere from Settings, leaves Settings where it was, and Budget then opens one that is left', async () => {
    localStorage.setItem(LAST_BUDGET_KEY, FIXTURE_SECOND_BUDGET_ID);
    const qc = open('/settings?section=budget');
    await screen.findByRole('article', { name: 'Trying things out' });
    await server.api.deleteBudget(FIXTURE_SECOND_BUDGET_ID, { confirmName: 'Trying things out', currentPassword: 'right' });
    void qc.invalidateQueries({ queryKey: keys.budgets });
    await waitFor(() => expect(screen.queryByRole('article', { name: 'Trying things out' })).toBeNull());
    expect(where()).toBe('/settings?section=budget');
    fireEvent.click(screen.getByRole('link', { name: 'Budget' }));
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe(FIXTURE_BUDGET_ID);
  });
});

describe('old addresses and storage', () => {
  it('opens an old /accounts/{id} bookmark on that account in the opened budget', async () => {
    // Not the first account, so landing on the accounts list would show another one.
    open('/accounts/bills?todo=1');
    await waitFor(() => expect(where()).toBe(`/b/${FIXTURE_BUDGET_ID}/accounts/bills?todo=1`));
    expect(await screen.findByRole('heading', { name: 'Bills account' })).toBeTruthy();
  });

  it('removes the unscoped view keys from before several budgets, without carrying them over', async () => {
    localStorage.setItem('budget-view', JSON.stringify({ layout: 'board' }));
    localStorage.setItem('register-view:everyday', JSON.stringify({ range: 'year' }));
    localStorage.setItem(`register-view:${FIXTURE_BUDGET_ID}:everyday`, JSON.stringify({ range: 'month' }));
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    expect(localStorage.getItem('budget-view')).toBeNull();
    expect(localStorage.getItem('register-view:everyday')).toBeNull();
    expect(localStorage.getItem(`register-view:${FIXTURE_BUDGET_ID}:everyday`)).not.toBeNull();
    // The list layout, not the old key's board: nothing was carried over.
    expect((await screen.findByRole('region', { name: 'Categories' })).className).not.toBe('board');
  });
});

describe('the account dialog', () => {
  it('does not follow a slow new account into its budget after the person has switched away', async () => {
    open(`/b/${FIXTURE_BUDGET_ID}/budget`);
    await screen.findByRole('region', { name: 'Categories' });
    fireEvent.click(screen.getByRole('button', { name: '+ Add account' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Slow savings' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add account' }));
    // Before the server answers, switch budget.
    fireEvent.click(screen.getByRole('button', { name: 'Household: budget menu' }));
    fireEvent.click(screen.getByRole('link', { name: 'Trying things out' }));
    await waitFor(async () => expect((await server.api.forBudget(FIXTURE_BUDGET_ID).listAccounts()).some((a) => a.name === 'Slow savings')).toBe(true));
    await new Promise((r) => setTimeout(r, 150));
    expect(where()).toBe(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
  });

  it('opens and saves a tracking account of kind Other', async () => {
    const created = await server.api.forBudget(FIXTURE_BUDGET_ID).createAccount({ name: 'Car', group: 'tracking', trackingKind: 'other', openingCents: 900000, asAt: '2026-12-01' });
    expect(created.trackingKind).toBe('other');
    const update = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateAccount');
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/${created.id}`);
    fireEvent.contextMenu(await within(await screen.findByRole('complementary', { name: 'Accounts' })).findByRole('link', { name: 'Car' }));
    const kind = screen.getByLabelText('Kind of account') as HTMLSelectElement;
    expect(kind.value).toBe('other');
    expect(kind.selectedOptions[0]?.textContent).toBe('Other');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Family car' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith(created.id, { name: 'Family car', trackingKind: 'other' }));
  });

  // A save that sends `loan` brings the repayment need back in step with the terms (LoanRepaymentBill.SyncAsync), so it
  // would undo a deliberate change to that need: a plain rename of a loan sends its name alone (TODO.md, "A deliberate
  // `none` on a loan's payment category").
  it('renames a loan with its name alone, sending no loan terms', async () => {
    const update = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'updateAccount');
    open(`/b/${FIXTURE_BUDGET_ID}/accounts/mortgage`);
    fireEvent.contextMenu(await within(await screen.findByRole('complementary', { name: 'Accounts' })).findByRole('link', { name: 'Home loan' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'House loan' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(update).toHaveBeenCalledTimes(1));
    expect(update.mock.calls[0]).toEqual(['mortgage', { name: 'House loan' }]);
  });
});
