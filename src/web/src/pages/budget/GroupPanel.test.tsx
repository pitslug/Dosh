import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The group panel on the budget page (owner, 4 December 2026; mockups/hidden.html, "Group panel"): a group's name renames,
// hides or deletes it. The whole app runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { reportBudgetGone } = await import('../../api/budgetGone');
const { App } = await import('../../App');
const { FIXTURE_MONTH } = await import('../../api/fixtures/seed');

const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
function open(layout: 'list' | 'runway' = 'list') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={qc}><MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${FIXTURE_MONTH}`]}><App /></MemoryRouter></QueryClientProvider>);
  return qc;
}
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const region = () => screen.findByRole('region', { name: /^(Categories|Runway)$/ });
const groupButton = async (name: string) => within(await region()).findByRole('button', { name, expanded: false });
const panel = (name: string) => screen.getByRole('dialog', { name: `Group ${name}` });
const toast = () => document.getElementById('toast')?.textContent;
async function hobbies() {
  const g = await home().createCategoryGroup({ name: 'Hobbies' });
  const paint = await home().createCategory({ groupId: g.id, name: 'Paint' });
  const clay = await home().createCategory({ groupId: g.id, name: 'Clay' });
  await home().setAllocation(FIXTURE_MONTH, paint.id, 3000);
  await home().setAllocation(FIXTURE_MONTH, clay.id, 1500);
  return { g, paint, clay };
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone }); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the group panel', () => {
  it('opens from a group\'s name with its name in a box, and OK saves a rename', async () => {
    open();
    fireEvent.click(await groupButton('Later'));
    const box = within(panel('Later')).getByLabelText('Group name') as HTMLInputElement;
    expect(box.value).toBe('Later');
    await waitFor(() => expect(document.activeElement).toBe(box));
    fireEvent.change(box, { target: { value: 'Someday' } });
    fireEvent.click(within(panel('Later')).getByRole('button', { name: 'OK' }));
    expect(await within(await region()).findByRole('button', { name: 'Someday' })).toBeTruthy();
    expect((await home().listCategories()).some((g) => g.name === 'Someday')).toBe(true);
  });

  it('asks with the server\'s totals, then returns them and hides every category of the group in one write; the group leaves the table', async () => {
    const { g } = await hobbies();
    open();
    fireEvent.click(await groupButton('Hobbies'));
    expect(within(panel('Hobbies')).queryByRole('button', { name: 'Delete' })).toBeNull();
    fireEvent.click(within(panel('Hobbies')).getByRole('button', { name: 'Hide' }));
    const question = await screen.findByRole('dialog', { name: 'Hide Hobbies' });
    expect(within(question).getByText('Hobbies holds $45.00.')).toBeTruthy();
    const spy = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'hideCategoryGroup');
    fireEvent.click(within(question).getByRole('button', { name: 'Return to Unallocated, then hide' }));
    await waitFor(() => expect(within(screen.getByRole('region', { name: 'Categories' })).queryByRole('button', { name: 'Hobbies' })).toBeNull());
    expect(toast()).toMatch(/^Returned \$45\.00 to Unallocated\. Hobbies hidden\. Show its categories again from Hidden \(\d+\), under the table\.$/);
    expect((await home().listCategories()).find((x) => x.id === g.id)?.categories.every((c) => c.isHidden)).toBe(true);
    spy.mockRestore();
  });

  it('names an overspent category and sends nothing', async () => {
    open();
    fireEvent.click(await groupButton('Living'));
    const spy = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'hideCategoryGroup');
    fireEvent.click(within(panel('Living')).getByRole('button', { name: 'Hide' }));
    const question = await screen.findByRole('dialog', { name: 'Hide Living' });
    expect(within(question).getByText(/^Eating out is overspent by \$[\d,.]+\. Cover it first\.$/)).toBeTruthy();
    expect(within(question).queryByRole('button', { name: 'Return to Unallocated, then hide' })).toBeNull();
    // Escape goes back to the panel, with Hide in focus.
    fireEvent.keyDown(within(question).getByRole('button', { name: 'Cancel' }), { key: 'Escape' });
    await waitFor(() => expect(document.activeElement?.textContent).toBe('Hide'));
    expect(spy).not.toHaveBeenCalled();
    spy.mockRestore();
  });

  it('shows an empty group, offers Delete there (never on the payment group), and deletes it', async () => {
    await home().createCategoryGroup({ name: 'Spare shelf' });
    open();
    fireEvent.click(await groupButton('Loans and cards'));
    expect(within(panel('Loans and cards')).queryByRole('button', { name: 'Delete' })).toBeNull();
    fireEvent.keyDown(within(panel('Loans and cards')).getByLabelText('Group name'), { key: 'Escape' });
    fireEvent.click(await groupButton('Spare shelf'));
    expect(within(panel('Spare shelf')).queryByRole('button', { name: 'Hide' })).toBeNull();
    fireEvent.click(within(panel('Spare shelf')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(within(screen.getByRole('region', { name: 'Categories' })).queryByRole('button', { name: 'Spare shelf' })).toBeNull());
    expect(toast()).toBe('Spare shelf deleted');
    expect((await home().listCategories()).some((x) => x.name === 'Spare shelf')).toBe(false);
  });

  it('leaves out a group whose categories are all hidden; its categories are under Hidden by its name', async () => {
    const { paint, clay } = await hobbies();
    await home().updateCategory(paint.id, { isHidden: true });
    await home().updateCategory(clay.id, { isHidden: true });
    open();
    await groupButton('Later');
    expect(within(await region()).queryByRole('button', { name: 'Hobbies' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: /^Hidden \(\d+\)$/ }));
    const list = await screen.findByRole('dialog', { name: 'Hidden' });
    expect(within(list).getByText('Hobbies')).toBeTruthy();
    expect(within(list).getByRole('button', { name: /^Show Paint/ })).toBeTruthy();
  });

  it('puts the focus on the Hidden control when its group leaves the page with the panel open', async () => {
    const { paint, clay } = await hobbies();
    const qc = open();
    fireEvent.click(await groupButton('Hobbies'));
    await waitFor(() => expect(document.activeElement).toBe(within(panel('Hobbies')).getByLabelText('Group name')));
    await home().updateCategory(paint.id, { isHidden: true });
    await home().updateCategory(clay.id, { isHidden: true });
    await qc.invalidateQueries();
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Group Hobbies' })).toBeNull());
    await waitFor(() => expect(document.activeElement?.textContent).toMatch(/^Hidden \(\d+\)$/));
  });

  it('is on the Runway too', async () => {
    open('runway');
    fireEvent.click(await groupButton('Later'));
    expect(within(panel('Later')).getByLabelText('Group name')).toBeTruthy();
    expect(must(screen.getByRole('dialog', { name: 'Group Later' }))).toBeTruthy();
  });
});
