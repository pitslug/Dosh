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
const paySection = () => within(screen.getByRole('region', { name: 'Pay' }));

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

  it('arriving on #pay, a later weekday change leaves the focus on the weekday, not the Pay heading', async () => {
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
