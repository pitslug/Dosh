import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// Merge into… and a group's Delete in the Categories window (owner, 4 December 2026; mockups/assets/windows.js). The whole
// app runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { App } = await import('../App');
const { FIXTURE_MONTH } = await import('../api/fixtures/seed');

const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const win = () => within(screen.getByRole('dialog', { name: 'Categories' }));
const row = (name: string) => within(must([...screen.getByRole('dialog', { name: 'Categories' }).querySelectorAll<HTMLElement>('li.mrow')]
  .find((li) => li.querySelector('.mname')?.textContent === name)));

async function categories() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={qc}><MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget`]}><App /></MemoryRouter></QueryClientProvider>);
  fireEvent.click(await screen.findByRole('button', { name: 'Household: budget menu' }));
  fireEvent.click(screen.getByRole('button', { name: 'Categories' }));
  await win().findByRole('group', { name: 'Group Bills' });
}
/** A group of its own with two categories, allocated in December. */
async function hobbies() {
  const g = await home().createCategoryGroup({ name: 'Hobbies' });
  const paint = await home().createCategory({ groupId: g.id, name: 'Paint' });
  const clay = await home().createCategory({ groupId: g.id, name: 'Clay' });
  await home().setAllocation(FIXTURE_MONTH, paint.id, 3000);
  return { g, paint, clay };
}
/** Opens a row's menu from its ⋯ (owner, 21 December 2026) and chooses `item`. */
function pick(name: string, item: string) {
  fireEvent.click(win().getByRole('button', { name: `More for ${name}` }));
  fireEvent.click(within(screen.getByRole('menu')).getByRole('menuitem', { name: item }));
}
/** The menu's choices for `name`, closing it again. */
function menuFor(name: string) {
  fireEvent.click(win().getByRole('button', { name: `More for ${name}` }));
  const words = within(screen.getByRole('menu')).getAllByRole('menuitem').map((b) => b.firstElementChild?.textContent);
  fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
  return words;
}
function choose(label: string) {
  const box = screen.getByRole('combobox', { name: 'Merge Paint into' });
  fireEvent.change(box, { target: { value: label } });
  fireEvent.keyDown(box, { key: 'Enter' });
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone }); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Merge into… in the Categories window', () => {
  it('asks first with the server\'s counts, then merges in one write and the category leaves the window', async () => {
    const { paint, clay } = await hobbies();
    await categories();
    pick('Paint', 'Merge into…');
    // Every category that takes money, by its full name; the category itself left out.
    const list = within(must(document.getElementById('mg-l')));
    expect(list.queryByText('Hobbies: Paint')).toBeNull();
    expect(list.getByText('Hobbies: Clay')).toBeTruthy();
    choose('Hobbies: Clay');

    const question = await row('Paint').findByText(/^Merge Paint into Hobbies: Clay\?/);
    expect(question.textContent).toBe('Merge Paint into Hobbies: Clay? The allocations of 1 month move to Hobbies: Clay. Paint is then deleted. This cannot be undone.');
    const spy = vi.spyOn(server.api.forBudget(FIXTURE_BUDGET_ID), 'mergeCategory');
    fireEvent.click(row('Paint').getByRole('button', { name: 'Yes, merge' }));

    await waitFor(() => expect(win().queryByText('Paint')).toBeNull());
    expect(await screen.findByText('Paint merged into Hobbies: Clay')).toBeTruthy();
    expect((await home().listCategories()).flatMap((g) => g.categories).some((c) => c.id === paint.id)).toBe(false);
    expect((await home().getBudget(FIXTURE_MONTH, 'month', 'now')).groups.flatMap((g) => g.categories).find((c) => c.id === clay.id)?.figures.allocatedCents).toBe(3000);
    spy.mockRestore();
  });

  it('says how many reconciled rows move, and Cancel or Escape puts the row back with nothing sent', async () => {
    const { paint } = await hobbies();
    const cash = must((await home().listAccounts()).find((a) => a.group === 'cash'));
    const t = await home().createTransaction({ accountId: cash.id, date: '2026-12-02', amountCents: -800, categoryId: paint.id, cleared: true });
    await home().reconcileAccount(cash.id, { bankBalanceCents: must((await home().listAccounts()).find((a) => a.id === cash.id)).clearedBalanceCents, addBalancingTransaction: false });
    expect(t.id).toBeTruthy();
    await categories();
    pick('Paint', 'Merge into…');
    choose('Hobbies: Clay');
    const question = await row('Paint').findByText(/^Merge Paint into/);
    expect(question.textContent).toContain('1 transaction and the allocations of 1 month move to Hobbies: Clay. 1 of the transactions is reconciled and stays reconciled.');
    fireEvent.click(row('Paint').getByRole('button', { name: 'Cancel' }));
    expect(row('Paint').queryByText(/^Merge Paint into/)).toBeNull();
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('More for Paint'));

    pick('Paint', 'Merge into…');
    choose('Hobbies: Clay');
    await row('Paint').findByText(/^Merge Paint into/);
    expect(fireEvent.keyDown(row('Paint').getByRole('button', { name: 'Yes, merge' }), { key: 'Escape' })).toBe(false);
    expect(row('Paint').queryByText(/^Merge Paint into/)).toBeNull();
    expect(screen.getByRole('dialog', { name: 'Categories' })).toBeTruthy();
  });

  it('says "1 transaction moves" when one transaction is all that moves', async () => {
    const { paint } = await hobbies();
    await home().setAllocation(FIXTURE_MONTH, paint.id, 0);
    const cash = must((await home().listAccounts()).find((a) => a.group === 'cash'));
    await home().createTransaction({ accountId: cash.id, date: '2026-12-02', amountCents: -800, categoryId: paint.id });
    await categories();
    pick('Paint', 'Merge into…');
    choose('Hobbies: Clay');
    const question = await row('Paint').findByText(/^Merge Paint into/);
    expect(question.textContent).toBe('Merge Paint into Hobbies: Clay? 1 transaction moves to Hobbies: Clay. Paint is then deleted. This cannot be undone.');
  });

  it('shows the server\'s refusal under the row when the preview refuses, and offers no Merge into… on a payment category', async () => {
    await hobbies();
    await home().hideCategory('2026-12', must((await home().listCategories()).flatMap((g) => g.categories).find((c) => c.name === 'Clay')).id);
    await categories();
    expect(menuFor('Credit card payment')).not.toContain('Merge into…');
    expect(menuFor('Utilities')).not.toContain('Merge into…');
    pick('Paint', 'Merge into…');
    choose('Hobbies: Clay');
    expect(await row('Paint').findByText('Clay is hidden. Show it before merging into it.')).toBeTruthy();
  });

  it('asks again with the new counts when a row arrived after the question (merge_changed), saving nothing', async () => {
    const { paint } = await hobbies();
    await categories();
    pick('Paint', 'Merge into…');
    choose('Hobbies: Clay');
    await row('Paint').findByText(/^Merge Paint into/);
    const cash = must((await home().listAccounts()).find((a) => a.group === 'cash'));
    await home().createTransaction({ accountId: cash.id, date: '2026-12-02', amountCents: -800, categoryId: paint.id });
    fireEvent.click(row('Paint').getByRole('button', { name: 'Yes, merge' }));
    expect(await row('Paint').findByText('Paint changed since you were asked: 1 transaction now, none of them reconciled. Nothing was merged; ask again.')).toBeTruthy();
    expect(row('Paint').getByText(/^Merge Paint into/).textContent).toContain('1 transaction and the allocations of 1 month move');
  });
});

describe('a group\'s Delete in the Categories window', () => {
  it('is offered only on a group with no categories (never the payment group), asks first, and deletes it', async () => {
    await home().createCategoryGroup({ name: 'Spare shelf' });
    await categories();
    expect(menuFor('group Bills')).toEqual(['Rename']);
    expect(menuFor('group Loans')).toEqual(['Rename']);
    expect(menuFor('group Cards')).toEqual(['Rename']);
    pick('group Spare shelf', 'Delete…');
    expect(win().getByText('Delete Spare shelf?')).toBeTruthy();
    fireEvent.click(win().getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(win().queryByRole('group', { name: 'Group Spare shelf' })).toBeNull());
    expect((await home().listCategories()).some((g) => g.name === 'Spare shelf')).toBe(false);
  });
});
