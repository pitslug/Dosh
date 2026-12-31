import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Api } from '../../api/api';
import type { NeedWrite } from '../../api/types';
import { budgetViewKey } from '../../budgets/paths';

// "Put what's left here" on flexible savings (owner, 1 January 2027; SPEC 4.46), the whole app against the invented server.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const month = () => home().getBudget('2026-12', 'month', 'now');
const dollars = (cents: number) => `$${(cents / 100).toLocaleString('en-AU', { minimumFractionDigits: 2 })}`;

async function select(name: string) {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout: 'list' }));
  openApp(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
  const cell = await screen.findByText(name, { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement);
  fireEvent.click(cell);
  return screen.findByRole('complementary', { name: `About ${name}` });
}
const save = (body: NeedWrite) => home().setNeed('buffer', body);
const BUTTON = /^Put what's left here/;

describe("Put what's left here", () => {
  it('puts all of Unallocated into flexible savings as one allocation, says what needs still ask, and Undo takes it back', async () => {
    const before = await month();
    const was = before.groups.flatMap((g) => g.categories).find((c) => c.id === 'buffer')?.figures.allocatedCents ?? 0;
    expect(before.fund.underfundedCents).toBeGreaterThan(0);
    const spy = vi.spyOn(home(), 'setAllocation');
    const panel = await select('Rainy day');
    const button = within(panel).getByRole('button', { name: `Put what's left here: ${dollars(before.unallocatedCents)}` });
    expect(within(panel).getByText(`Needs are still short by ${dollars(before.fund.underfundedCents)}.`)).toBeTruthy();
    button.focus();
    fireEvent.click(button);
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', 'buffer', was + before.unallocatedCents, 'month', 'now'));
    // Nothing left: the button stays, focus and all, and does nothing more.
    const spent = await within(panel).findByRole('button', { name: "Put what's left here: $0.00" });
    expect(spent.getAttribute('aria-disabled')).toBe('true');
    expect(document.activeElement).toBe(spent);
    expect(within(panel).queryByText(/^Needs are still short/)).toBeNull();
    fireEvent.click(spent);
    expect(spy).toHaveBeenCalledTimes(1);
    expect((await month()).unallocatedCents).toBe(0);
    fireEvent.click(screen.getByRole('button', { name: /^Undo/ }));
    await waitFor(async () => expect((await month()).unallocatedCents).toBe(before.unallocatedCents));
  });

  it('is offered with no set amount too, and never on critical savings or on spending', async () => {
    await save({ kind: 'none', priority: 'savings' });
    expect(within(await select('Rainy day')).getByRole('button', { name: BUTTON })).toBeTruthy();
    cleanup();
    await save({ kind: 'monthly', amountCents: 20000, priority: 'criticalSavings' });
    expect(within(await select('Rainy day')).queryByRole('button', { name: BUTTON })).toBeNull();
    cleanup();
    expect(within(await select('Groceries')).queryByRole('button', { name: BUTTON })).toBeNull();
  });

  it('a held Enter does not press it', async () => {
    const button = within(await select('Rainy day')).getByRole('button', { name: BUTTON });
    expect(fireEvent.keyDown(button, { key: 'Enter', repeat: true })).toBe(false);
  });

  it('the row and the panel say which savings is which', async () => {
    let panel = await select('Rainy day');
    expect(within(panel).getByText('Savings, flexible')).toBeTruthy();
    expect(screen.getByText('Rainy day', { selector: 'td.name > button.nm' }).closest('td')?.querySelector('.prio')?.textContent).toBe('flexible');
    cleanup();
    await save({ kind: 'monthly', amountCents: 20000, priority: 'criticalSavings' });
    panel = await select('Rainy day');
    expect(within(panel).getByText('Savings, critical')).toBeTruthy();
    expect(screen.getByText('Rainy day', { selector: 'td.name > button.nm' }).closest('td')?.querySelector('.prio')?.textContent).toBe('critical');
  });
});
