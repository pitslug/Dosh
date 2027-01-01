import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// Snoozing a need for a month (owner, 1 January 2027; SPEC 4.47), the whole app against the invented server.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');
const { findCategory, maySnooze } = await import('../../budget/logic');
const { formatMoney } = await import('../../money');
const { ApiError } = await import('../../api/api');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const month = (m = '2026-12') => home().getBudget(m, 'month', 'now');
const toast = () => document.getElementById('toast')?.textContent;
type Found = NonNullable<ReturnType<typeof findCategory>>;
const leaves = async () => (await month()).groups.flatMap((g) => g.categories).flatMap((c) => (c.items.length ? c.items : [c]));
/** A top-level category that is short in December, and one that is not. */
async function named(want: (c: Found) => boolean): Promise<Found> {
  const c = (await month()).groups.flatMap((g) => g.categories).find((x) => !x.items.length && want(x));
  if (!c) throw new Error('The invented budget has no such category.');
  return c;
}
const aShort = () => named((c) => c.figures.status === 'short' && !c.bill);

function open(layout: 'list' | 'board' = 'list') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  openApp(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
}
const cellOf = (name: string) => screen.findByText(name, { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement);
async function select(name: string) {
  open();
  fireEvent.click(await cellOf(name));
  return screen.findByRole('complementary', { name: `About ${name}` });
}

describe('Snooze', () => {
  it('in the panel takes a short category out of Underfunded for the month, in grey, and Unsnooze puts it back, the focus staying on the link', async () => {
    const c = await aShort(), before = (await month()).fund.underfundedCents;
    const panel = await select(c.name);
    expect(within(panel).getByText('Short this month')).toBeTruthy();
    const link = within(panel).getByRole('button', { name: 'Snooze' });
    link.focus();
    fireEvent.click(link);
    expect((await within(panel).findByText('Snoozed for December')).className).toBe('pill snoozed');
    expect(document.activeElement).toBe(within(panel).getByRole('button', { name: 'Unsnooze' }));
    expect(toast()).toBe(`${c.name} is snoozed for December`);
    const row = (await cellOf(c.name)).closest('tr') as HTMLElement;
    expect(row.querySelector('.pill')?.className).toContain('snoozed');
    expect((await month()).fund.underfundedCents).toBe(before - c.figures.underfundedCents);
    // Only this month: the next one asks as ever.
    expect((await month('2027-01')).groups.flatMap((g) => g.categories).find((x) => x.id === c.id)?.figures.snoozedCents).toBe(0);

    fireEvent.click(within(panel).getByRole('button', { name: 'Unsnooze' }));
    expect(await within(panel).findByText('Short this month')).toBeTruthy();
    expect(toast()).toBe(`${c.name} is no longer snoozed`);
    expect((await month()).fund.underfundedCents).toBe(before);
  });

  it('is in the row menu as S, naming the month, and gives the focus back to the row', async () => {
    const c = await aShort();
    open();
    const row = (await cellOf(c.name)).closest('tr') as HTMLElement;
    fireEvent.contextMenu(row, { clientX: 10, clientY: 10 });
    const item = within(screen.getByRole('menu')).getByRole('menuitem', { name: /^Snooze for December/ });
    expect(item.getAttribute('aria-keyshortcuts')).toBe('S');
    fireEvent.keyDown(document.activeElement as Element, { key: 's' });
    await waitFor(() => expect(toast()).toBe(`${c.name} is snoozed for December`));
    expect(document.activeElement).toBe((await cellOf(c.name)).closest('tr'));
    await waitFor(async () => expect((await cellOf(c.name)).closest('tr')?.querySelector('.pill.snoozed')).toBeTruthy());
    fireEvent.contextMenu((await cellOf(c.name)).closest('tr') as HTMLElement, { clientX: 10, clientY: 10 });
    fireEvent.click(within(screen.getByRole('menu')).getByRole('menuitem', { name: /^Unsnooze/ }));
    await waitFor(() => expect(toast()).toBe(`${c.name} is no longer snoozed`));
  });

  it('is offered only on a category that is short, never on one holding line items', async () => {
    const fine = await named((c) => c.figures.status === 'covered');
    expect(within(await select(fine.name)).queryByRole('button', { name: /nooze/ })).toBeNull();
    cleanup();
    const parent = (await month()).groups.flatMap((g) => g.categories).find((c) => c.items.length > 0);
    if (!parent) throw new Error('The invented budget has no line items.');
    const panel = await select(parent.name);
    expect(within(panel).queryByRole('button', { name: /nooze/ })).toBeNull();
    await expect(home().snoozeNeed('2026-12', parent.id, true)).rejects.toMatchObject({ status: 409, message: `${parent.name} holds line items. Snooze its line items instead.` });
  });

  it('sends one write however often it is pressed, and says a refusal', async () => {
    const c = await aShort();
    const panel = await select(c.name);
    const spy = vi.spyOn(home(), 'snoozeNeed').mockRejectedValue(new ApiError(409, 'No.'));
    const link = within(panel).getByRole('button', { name: 'Snooze' });
    fireEvent.click(link);
    fireEvent.click(link);
    await waitFor(() => expect(toast()).toBe('No.'));
    expect(spy).toHaveBeenCalledTimes(1);
    expect(spy).toHaveBeenCalledWith('2026-12', c.id, true, 'month', 'now');
    expect(within(panel).getByRole('button', { name: 'Snooze' })).toBeTruthy();
  });

  it('leaves a snoozed category out of Fund underfunded and Fund until next pay', async () => {
    // One that both of them fund while it is not snoozed, taken from a server of its own.
    const other = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
    const untilPay = (await other.fundUntilPay('2026-12', 'now', true)).funded.map((f) => f.categoryId);
    const first = (await leaves()).find((c) => c.figures.underfundedCents > 0 && untilPay.includes(c.id));
    if (!first) throw new Error('Nothing in the invented budget is funded by both.');
    await home().snoozeNeed('2026-12', first.id, true);
    const pay = await home().fundUntilPay('2026-12', 'now', true);
    expect(pay.funded.map((f) => f.categoryId)).toEqual(untilPay.filter((id) => id !== first.id));
    const all = await home().fundUnderfunded('2026-12', undefined, 'month', 'now', true);
    expect(all.funded.map((f) => f.categoryId)).not.toContain(first.id);
    expect(findCategory(all.month.groups, first.id)?.figures.snoozedCents).toBeGreaterThan(0);
  });

  it('in another month is a press of its own while the first is on its way; the same month again says it is being saved', async () => {
    const c = await aShort();
    const panel = await select(c.name);
    const real = home().snoozeNeed.bind(home());
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const spy = vi.spyOn(home(), 'snoozeNeed').mockImplementation(async (...args) => { await held; return real(...args); });
    try {
      fireEvent.click(within(panel).getByRole('button', { name: 'Snooze' }));
      fireEvent.click(within(panel).getByRole('button', { name: 'Snooze' }));
      expect(toast()).toBe(`The last change to ${c.name} is still being saved.`);
      expect(spy).toHaveBeenCalledTimes(1);
      fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
      await waitFor(() => expect(within(screen.getByRole('complementary', { name: `About ${c.name}` })).getByRole('heading', { name: 'January' })).toBeTruthy());
      fireEvent.click(within(screen.getByRole('complementary', { name: `About ${c.name}` })).getByRole('button', { name: 'Snooze' }));
      expect(spy.mock.calls.map((x) => x[0])).toEqual(['2026-12', '2027-01']);
    } finally { release(); }
    await waitFor(async () => expect((await month('2027-01')).groups.flatMap((g) => g.categories).find((x) => x.id === c.id)?.figures.snoozedCents).toBeGreaterThan(0));
  });

  it('greys a Board tile, and is not offered on the buffer in effect', async () => {
    const c = await aShort();
    await home().snoozeNeed('2026-12', c.id, true);
    open('board');
    const tile = (await screen.findByText(c.name, { selector: '.tile *' })).closest('.tile') as HTMLElement;
    expect(tile.className).toContain('snoozed');
    const data = await month(), buffer = data.buffer;
    if (!buffer?.inEffect) throw new Error('The invented budget has no buffer in effect.');
    const b = findCategory(data.groups, buffer.categoryId) as Found;
    expect(b.figures.underfundedCents).toBeGreaterThan(0);
    expect(maySnooze(data, b)).toBe(false);
    expect(maySnooze({ ...data, buffer: null }, b)).toBe(true);
  });

  it('says what a snooze does not change on a need by a date', async () => {
    const bill = await named((c) => !!c.bill?.dueDate && c.figures.status === 'short');
    const panel = await select(bill.name);
    fireEvent.click(within(panel).getByRole('button', { name: 'Snooze' }));
    expect(await within(panel).findByText(bill.bill?.dueDate?.startsWith('2026-12') ? /^It is still due \d+ December\.$/ : 'The months left will ask for more.')).toBeTruthy();
    expect(within(panel).getByText('Needed').nextElementSibling?.textContent).toBe(formatMoney(bill.figures.monthNeededCents));
  });
});
