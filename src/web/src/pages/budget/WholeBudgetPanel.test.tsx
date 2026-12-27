import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, createEvent, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Api } from '../../api/api';
import type { BudgetMonth, WholeBudget } from '../../api/types';
import { budgetViewKey } from '../../budgets/paths';

// The whole budget's panel (owner, 27 December 2026; SPEC 4.46): the whole app against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

type Layout = 'list' | 'runway' | 'board';
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
function open(layout: Layout = 'list', month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ mode: 'now', layout }));
  return openApp(`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`);
}
/** Every read answers with these changes to the invented server's own answer. */
function serve(change: (m: BudgetMonth) => BudgetMonth) {
  const budget = home(), real = budget.getBudget.bind(budget);
  vi.spyOn(budget, 'getBudget').mockImplementation(async (...args) => change(await real(...args)));
}
const serveWhole = (w: Partial<WholeBudget>) => serve((m) => ({ ...m, wholeBudget: { ...m.wholeBudget, ...w } }));

const whole = () => screen.findByRole('complementary', { name: 'About the whole budget' });
const about = (name: string) => screen.findByRole('complementary', { name: `About ${name}` });
const rowOf = async (id: string) => waitFor(() => {
  const el = document.querySelector<HTMLElement>(`[data-cat="${id}"]`);
  if (!el) throw new Error(`no row for ${id}`);
  return el;
});
/** A line of the table by its first cell's words, as [so far, plan, average]. */
function line(panel: HTMLElement, name: string): string[] {
  const row = [...panel.querySelectorAll('tbody tr')].find((r) => r.querySelector('th')?.textContent?.replace(/^[▸▾]\s*/, '') === name);
  if (!row) throw new Error(`no line called ${name}`);
  return [...row.querySelectorAll('td')].map((c) => c.textContent ?? '');
}
const names = (panel: HTMLElement) => [...panel.querySelectorAll('tbody tr')].map((r) => r.querySelector('th')?.textContent?.replace(/^[▸▾]\s*/, ''));

describe('choosing a category, and clearing the choice', () => {
  it.each<Layout>(['list', 'runway', 'board'])('nothing is chosen when the page opens, and a click chooses then clears on the %s', async (layout) => {
    open(layout);
    await whole();
    const row = await rowOf('groceries');
    expect(document.querySelectorAll('.sel[data-cat]')).toHaveLength(0);
    fireEvent.click(row, { detail: 1 });
    await about('Groceries');
    expect(screen.queryByRole('complementary', { name: 'About the whole budget' })).toBeNull();
    // The second click of a double click is not a second press.
    fireEvent.click(row, { detail: 2 });
    await about('Groceries');
    fireEvent.click(row, { detail: 1 });
    await whole();
    fireEvent.click(row, { detail: 2 });
    await whole();
  });

  it.each<Layout>(['list', 'runway'])('Enter on a row chooses and clears it and Escape clears it on the %s; a held Enter does it once', async (layout) => {
    open(layout);
    await whole();
    const row = await rowOf('groceries');
    fireEvent.keyDown(row, { key: 'Enter' });
    await about('Groceries');
    fireEvent.keyDown(row, { key: 'Enter', repeat: true });
    await about('Groceries');
    fireEvent.keyDown(row, { key: 'Enter' });
    await whole();
    fireEvent.keyDown(row, { key: 'Enter' });
    await about('Groceries');
    fireEvent.keyDown(row, { key: 'Escape' });
    await whole();
    // Nothing chosen: Escape is not the row's to take.
    const again = createEvent.keyDown(row, { key: 'Escape' });
    fireEvent(row, again);
    expect(again.defaultPrevented).toBe(false);
    await whole();
  });

  it('Escape clears a chosen tile on the Board, and a held Enter there is refused', async () => {
    open('board');
    const tile = await rowOf('groceries');
    fireEvent.click(tile, { detail: 0 });
    await about('Groceries');
    expect(fireEvent.keyDown(tile, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(tile, { key: 'Enter' })).toBe(true);
    fireEvent.keyDown(tile, { key: 'Escape' });
    await whole();
  });

  it('a click on another row chooses that one, and opening a row’s Allocated box or menu never clears it', async () => {
    open();
    fireEvent.click(await rowOf('groceries'));
    await about('Groceries');
    fireEvent.click(await rowOf('fuel'));
    await about('Fuel');
    const row = await rowOf('fuel');
    fireEvent.contextMenu(row);
    await about('Fuel');
    fireEvent.click(within(row).getByRole('button', { name: /^Allocated/ }));
    await about('Fuel');
  });

  it('Whole budget in a category’s panel clears the choice and gives the focus to its row, the buffer’s panel included', async () => {
    open();
    for (const [id, name] of [['groceries', 'Groceries'], ['monthly-buffer', 'Monthly buffer']] as const) {
      fireEvent.click(await rowOf(id));
      fireEvent.click(within(await about(name)).getByRole('button', { name: '‹ Whole budget' }));
      await whole();
      expect(document.activeElement).toBe(await rowOf(id));
    }
  });

  it('with the row not drawn, the focus goes to the panel’s heading', async () => {
    open();
    fireEvent.click(await rowOf('groceries'));
    const panel = await about('Groceries');
    const group = (await home().getBudget('2026-12', 'month', 'now')).groups.find((g) => g.categories.some((c) => c.id === 'groceries'));
    fireEvent.click(screen.getByRole('button', { name: `Hide categories in ${group?.name}` }));
    await waitFor(() => expect(document.querySelector('[data-cat="groceries"]')).toBeNull());
    fireEvent.click(within(panel).getByRole('button', { name: '‹ Whole budget' }));
    expect(document.activeElement).toBe(within(await whole()).getByRole('heading', { name: 'Whole budget' }));
  });
});

describe('the figures', () => {
  it('draws the server’s figures as they are, whatever they add up to', async () => {
    const f = (monthCents: number | null, planCents: number | null, averageCents: number | null) => ({ monthCents, planCents, averageCents });
    serveWhole({
      make: f(100_00, 200_00, 300_00), spend: f(11_00, 12_00, 13_00),
      levels: [{ level: 'critical', ...f(1_00, 2_00, 3_00), items: [{ categoryId: 'groceries', name: 'Groceries', ...f(7_00, 8_00, 9_00) }] },
        { level: 'noNeed', ...f(4_00, 5_00, 6_00), items: [{ categoryId: null, name: 'Uncategorised', ...f(4_00, 0, 0) }] }],
      save: { level: 'savings', ...f(21_00, 22_00, 23_00), items: [] }, leftOver: f(null, 31_00, -32_00),
    });
    open();
    const panel = await whole();
    expect(line(panel, 'You make')).toEqual(['$100', '$200', '$300']);
    expect(line(panel, 'You spend')).toEqual(['$11', '$12', '$13']);
    expect(line(panel, 'Critical')).toEqual(['$1', '$2', '$3']);
    expect(line(panel, 'You save')).toEqual(['$21', '$22', '$23']);
    expect(line(panel, 'Left over')).toEqual(['–', '$31', '−$32']);
    fireEvent.click(within(panel).getByRole('button', { name: 'Critical' }));
    expect(line(panel, 'Groceries')).toEqual(['$7', '$8', '$9']);
    fireEvent.click(within(panel).getByRole('button', { name: 'No need set' }));
    // Uncategorised is no category: plain words.
    expect(line(panel, 'Uncategorised')).toEqual(['$4', '$0', '$0']);
    expect(within(panel).queryByRole('button', { name: 'Uncategorised' })).toBeNull();
  });

  it('a level opens to its categories and closes; a category’s name chooses it and the focus goes to its row', async () => {
    open();
    const panel = await whole();
    const level = within(panel).getByRole('button', { name: 'Critical' });
    expect(level.getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(level);
    expect(level.getAttribute('aria-expanded')).toBe('true');
    fireEvent.click(within(panel).getByRole('button', { name: 'Home loan repayment' }));
    await about('Home loan repayment');
    expect(document.activeElement).toBe(await rowOf('homeloan'));
    // Back again, the level is still as it was left.
    fireEvent.click(within(await about('Home loan repayment')).getByRole('button', { name: '‹ Whole budget' }));
    const back = within(await whole()).getByRole('button', { name: 'Critical' });
    expect(back.getAttribute('aria-expanded')).toBe('true');
    fireEvent.click(back);
    expect(names(await whole())).not.toContain('Home loan repayment');
  });

  it('a line item has no tile on the Board, so its panel takes the focus', async () => {
    open('board');
    const read = await home().getBudget('2026-12', 'month', 'now');
    const item = read.groups.flatMap((g) => g.categories).find((c) => c.items.length)?.items[0];
    if (!item) throw new Error('no line item');
    const level = read.wholeBudget.levels.find((l) => l.items.some((i) => i.categoryId === item.id));
    const panel = await whole();
    const button = within(panel).getByRole('button', { name: { critical: 'Critical', important: 'Important', flexible: 'Flexible', noNeed: 'No need set', savings: 'You save' }[level?.level ?? 'savings'] });
    if (button.getAttribute('aria-expanded') === 'false') fireEvent.click(button);
    fireEvent.click(within(panel).getByRole('button', { name: item.name }));
    expect(document.activeElement).toBe(within(await about(item.name)).getByRole('button', { name: '‹ Whole budget' }));
  });

  it('says how far the plan is over, with Flexible open at first; a plan that fits says nothing and opens nothing', async () => {
    const read = await home().getBudget('2026-12', 'month', 'now');
    expect(read.wholeBudget.leftOver.planCents).toBeGreaterThan(0);
    open();
    let panel = await whole();
    expect(panel.textContent).not.toContain('Plan is over');
    expect(within(panel).getByRole('button', { name: 'Flexible' }).getAttribute('aria-expanded')).toBe('false');
    cleanup();
    serveWhole({ leftOver: { monthCents: null, planCents: -151_00, averageCents: 0 } });
    open();
    panel = await whole();
    expect(panel.textContent).toContain('Plan is over by $151 a month.');
    const flexible = within(panel).getByRole('button', { name: 'Flexible' });
    expect(flexible.getAttribute('aria-expanded')).toBe('true');
    fireEvent.click(flexible);
    expect(flexible.getAttribute('aria-expanded')).toBe('false');
  });

  it('with no pay the plan has no make and Set up pay opens the Income window', async () => {
    const f = { monthCents: 0, planCents: null, averageCents: null };
    serveWhole({ make: f, leftOver: f });
    open();
    const panel = await whole();
    expect(line(panel, 'You make')).toEqual(['$0', '–', '–']);
    fireEvent.click(within(panel).getByRole('button', { name: 'Set up pay' }));
    expect(await screen.findByRole('dialog', { name: 'Income' })).toBeTruthy();
  });

  it.each([
    ['2026-12', 'So far', 'So far: what is entered for this month.'], ['2026-11', 'Nov', 'Nov: what came in, was spent and was put away in November 2026.'],
  ])('%s is headed %s, and the tip says what each column is', async (month, heading, words) => {
    open('list', month);
    const panel = await whole();
    expect(within(panel).getAllByRole('columnheader').slice(1).map((h) => h.textContent)).toEqual([heading, 'Plan', 'Average']);
    fireEvent.click(within(panel).getByRole('button', { name: 'About these figures' }));
    expect(panel.textContent).toContain(words);
    expect(panel.textContent).toContain('over the last 12 whole months.');
  });

  it.each([
    [{ overspentCount: 1, shortCount: 3 }, '1 category overspent'], [{ overspentCount: 0, shortCount: 2 }, '2 categories short'],
    [{ overspentCount: 0, shortCount: 0 }, 'Every need is met'],
  ])('says the month’s state from the server’s counts: %o', async (counts, words) => {
    serveWhole(counts);
    open();
    expect((await whole()).querySelector('.pill')?.textContent).toBe(words);
  });

  it('an empty budget has no panel', async () => {
    serve((m) => ({ ...m, groups: [] }));
    open();
    await screen.findByRole('region', { name: 'Categories' });
    expect(document.getElementById('category-panel')).toBeNull();
  });
});

/** Unallocated covers everything underfunded, and the write meets it all: the fixtures' own December never has enough. */
function enough() {
  const fund = vi.spyOn(home(), 'fundUnderfunded');
  serve((m) => {
    const left = fund.mock.calls.length ? 0 : m.fund.underfundedCents;
    return { ...m, fund: { ...m.fund, underfundedCents: left, fromUnallocatedCents: left } };
  });
  return fund;
}

const headline = () => screen.findByRole('region', { name: 'Headline figures' });
const stillShort = () => [...document.querySelectorAll('.fundnote')].map((n) => n.textContent);
/** Funds what Unallocated covers, from the panel, which leaves some short; the note says what. */
async function fundWhatThereIs() {
  fireEvent.click(within(await whole()).getByRole('button', { name: /^Fund this month/ }));
  const box = await screen.findByRole('dialog', { name: /^Fund \$.* underfunded$/ });
  fireEvent.click(within(box).getByRole('button', { name: 'Fund' }));
  await waitFor(() => expect(stillShort()).toEqual([expect.stringMatching(/^Allocated \$342\.00 .*Still short: /)]));
}

it.each<Layout>(['list', 'board'])('a savings category says what it saves on the %s', async (layout) => {
  open(layout);
  expect((await rowOf('buffer')).textContent).toContain('Saving $200 a month');
});

describe('the Fund buttons', () => {
  it('what a press left short is said once, whatever is chosen, and only while it is so', async () => {
    open();
    await fundWhatThereIs();
    // Choosing a category takes the panel away, not what is still short.
    fireEvent.click(await rowOf('groceries'));
    await about('Groceries');
    expect(stillShort()).toHaveLength(1);
    // It is about December: another month never shows it, and December does again.
    fireEvent.click(screen.getByRole('button', { name: 'Previous month' }));
    await waitFor(() => expect(screen.getByRole('heading', { level: 1 }).textContent).toContain('November 2026'));
    await waitFor(() => expect(stillShort()).toEqual([]));
    fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
    await waitFor(() => expect(stillShort()).toHaveLength(1));
    // Funding the rest from the headline makes it untrue.
    fireEvent.click(within(await headline()).getByRole('button', { name: 'Fund it' }));
    const box = await screen.findByRole('dialog', { name: /^Fund \$.* underfunded$/ });
    fireEvent.click(within(box).getAllByRole('option').at(-1) as HTMLElement);
    if (screen.queryByRole('dialog', { name: /underfunded$/ })) fireEvent.click(within(box).getByRole('button', { name: 'Fund' }));
    await waitFor(() => expect(within(document.querySelector('.hlbar') as HTMLElement).getByText('every need is met')).toBeTruthy());
    expect(stillShort()).toEqual([]);
  });

  it('what is still short goes from the screen when another category is short by the same amount instead', async () => {
    open();
    await fundWhatThereIs();
    const m = await home().getBudget('2026-12', 'month', 'now');
    await home().moveMoney('2026-12', { fromCategoryId: 'rates', toCategoryId: m.buffer?.categoryId ?? '', amountCents: m.fund.underfundedCents });
    expect((await home().getBudget('2026-12', 'month', 'now')).fund.underfundedCents).toBe(m.fund.underfundedCents);
    // Away and back, so the page reads December again.
    fireEvent.click(screen.getByRole('button', { name: 'Previous month' }));
    await waitFor(() => expect(screen.getByRole('heading', { level: 1 }).textContent).toContain('November 2026'));
    fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
    await waitFor(() => expect(within(document.querySelector('.hlbar') as HTMLElement).getByRole('button', { name: 'Fund it' })).toBeTruthy());
    await waitFor(() => expect(stillShort()).toEqual([]));
  });

  it('one run at a time: while the panel’s is on its way the headline’s button waits too', async () => {
    const real = home().fundUnderfunded.bind(home());
    let release = () => {};
    const held = new Promise<void>((r) => { release = r; });
    const fund = enough().mockImplementation(async (...args) => { const answer = await real(...args); await held; return answer; });
    try {
      open();
      const panel = await whole();
      const other = within(await headline()).getByRole('button', { name: 'Fund it' });
      fireEvent.click(within(panel).getByRole('button', { name: /^Fund this month/ }));
      await waitFor(() => expect(other.getAttribute('aria-disabled')).toBe('true'));
      fireEvent.click(other);
      expect(fund).toHaveBeenCalledTimes(1);
    } finally { release(); }
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/^Allocated \$/));
    expect(fund).toHaveBeenCalledTimes(1);
  });

  it('a held Enter on a level, a category’s name or Whole budget is refused', async () => {
    open();
    const panel = await whole();
    const level = within(panel).getByRole('button', { name: /Important/ });
    expect(fireEvent.keyDown(level, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(level);
    const name = within(panel).getByRole('button', { name: 'Groceries' });
    expect(fireEvent.keyDown(name, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(name);
    expect(fireEvent.keyDown(within(await about('Groceries')).getByRole('button', { name: /Whole budget/ }), { key: 'Enter', repeat: true })).toBe(false);
  });

  it('fund as the headline’s own do: the same write and the same words, and both figures are the server’s', async () => {
    const read = await home().getBudget('2026-12', 'month', 'now');
    const total = (read.fund.underfundedCents / 100).toLocaleString('en-AU', { minimumFractionDigits: 2 });
    const fund = enough();
    open();
    const panel = await whole();
    expect(within(panel).getByRole('button', { name: /^Fund until next pay: \$/ })).toBeTruthy();
    fireEvent.click(within(panel).getByRole('button', { name: `Fund this month: $${total}` }));
    await waitFor(() => expect(fund).toHaveBeenCalledTimes(1));
    expect(fund.mock.calls[0]?.slice(0, 5)).toEqual(['2026-12', undefined, 'month', 'now', false]);
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toMatch(/^Allocated \$/));
    // Everything is met: the button has gone.
    await waitFor(() => expect(within(panel).queryByRole('button', { name: /^Fund this month/ })).toBeNull());
  });

  it('a press that funds everything puts the lost focus on the panel’s heading', async () => {
    enough();
    open();
    const panel = await whole();
    const button = within(panel).getByRole('button', { name: /^Fund this month/ });
    button.focus();
    fireEvent.click(button);
    await waitFor(() => expect(document.activeElement).toBe(within(panel).getByRole('heading', { name: 'Whole budget' })));
  });

  it('asks in the same box, opened at the panel’s button, when Unallocated does not cover it', async () => {
    serve((m) => ({ ...m, fund: { ...m.fund, fromUnallocatedCents: 100 } }));
    open();
    const panel = await whole();
    const button = within(panel).getByRole('button', { name: /^Fund this month/ });
    fireEvent.click(button);
    const box = await screen.findByRole('dialog', { name: /^Fund \$.* underfunded$/ });
    fireEvent.keyDown(within(box).getByRole('listbox'), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(button);
  });

  it('names another month, and offers until next pay only in today’s', async () => {
    serve((m) => ({ ...m, fund: { underfundedCents: 5_00, fromUnallocatedCents: 5_00, untilPay: null } }));
    open('list', '2027-01');
    const panel = await whole();
    await waitFor(() => expect(within(panel).getByRole('button', { name: 'Fund January: $5.00' })).toBeTruthy());
    expect(within(panel).queryByRole('button', { name: /until next pay/ })).toBeNull();
  });

  it('are not there with nothing to fund', async () => {
    serve((m) => ({ ...m, fund: { underfundedCents: 0, fromUnallocatedCents: 0, untilPay: null } }));
    open();
    expect(within(await whole()).queryAllByRole('button', { name: /^Fund/ })).toHaveLength(0);
  });
});
