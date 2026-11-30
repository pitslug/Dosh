import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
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

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}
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
});
