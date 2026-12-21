import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetBuffer, BufferNotInEffect } from '../../api/types';
import { budgetViewKey } from '../../budgets/paths';

// The monthly buffer on the budget page (owner, 2 December 2026; mockups/buffer.html). The household's buffer holds
// 1,700.00; December 2026 (four Fridays) puts in 203.33 and January 2027 (five) draws 406.67.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

// Marks a category hidden holding what it holds, as data hidden before Hide became the one way (owner, 21 December 2026).
let captured: (categoryId: string) => void = () => { throw new Error('No budget yet.'); };
const legacyHide = { hideHoldingMoney: (budgetId: string, hide: (categoryId: string) => void) => { if (budgetId === FIXTURE_BUDGET_ID) captured = hide; } };
// The fixtures make a budget when it is first reached, which hands over its hide.
const hideHolding = (categoryId: string) => { void home(); captured(categoryId); };
beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true, ...legacyHide }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const BUFFER = 'Monthly buffer';

function open(month = '2026-12') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout: 'list' }));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const nameCell = (name: string) => screen.findByText(name, { selector: 'td.name, td.name > button.nm' }).then((e) => e.closest('td') as HTMLElement);
async function select(name: string) {
  fireEvent.click(await nameCell(name));
  return screen.findByRole('complementary', { name: `About ${name}` });
}
/** The read as the server sends it, with the buffer object replaced. */
function bufferIs(change: (b: BudgetBuffer | null) => BudgetBuffer | null) {
  const original = home().getBudget.bind(home());
  vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => {
    const month = await original(m, s, mode);
    return { ...month, buffer: change(month.buffer) };
  });
}

describe('the buffer’s row', () => {
  it('carries the quiet mark, out of the name, its words the row’s description, and the short month’s sub-line', async () => {
    open();
    const cell = await nameCell(BUFFER);
    const row = cell.closest('tr') as HTMLElement;
    const mark = row.querySelector('.bufmark');
    expect(mark?.getAttribute('aria-hidden')).toBe('true');
    expect(document.getElementById(row.getAttribute('aria-describedby') ?? '')?.textContent).toBe('This budget’s monthly buffer');
    expect(row.contains(document.getElementById(row.getAttribute('aria-describedby') ?? ''))).toBe(false);
    expect(cell.querySelector('small')?.textContent).toBe('Buffer for weekly and fortnightly Needs');
  });

  it('says what it releases in a long month', async () => {
    open('2027-01');
    expect((await nameCell(BUFFER)).querySelector('small')?.textContent).toBe('Releases $406.67 in January');
  });

  it('marks no other row', async () => {
    open();
    await nameCell(BUFFER);
    expect(document.querySelectorAll('tr .bufmark')).toHaveLength(1);
  });
});

describe('the buffer’s panel in a short month', () => {
  it('shows the description and what the month puts in, with no Now or Plan boxes, Set Needs or Move money', async () => {
    open();
    const panel = await select(BUFFER);
    expect(panel.querySelector('h2 .bufmark')?.getAttribute('aria-hidden')).toBe('true');
    const about = within(panel).getByRole('button', { name: 'About the monthly buffer' });
    expect(document.getElementById(about.getAttribute('aria-controls') ?? '')?.textContent)
      .toBe('Holds the difference between Plan and Needed for weekly and fortnightly categories, so they keep round figures.');
    expect(panel.querySelector('.buffig')?.textContent).toMatch(/^December puts in\$203\.33Plan less Needed for 4 weekly and fortnightly categories$/);
    expect(panel.querySelector('.pair')).toBeNull();
    expect(within(panel).queryByRole('button', { name: /Set Needs|^Move money$|Cover overspending/ })).toBeNull();
  });

  it('funds the buffer with an ordinary allocation of the server’s figure, then reads ✓ Buffer funded', async () => {
    const spy = vi.spyOn(home(), 'setAllocation');
    open();
    const panel = await select(BUFFER);
    fireEvent.click(await within(panel).findByRole('button', { name: 'Fund buffer: $203.33' }));
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2026-12', 'monthly-buffer', 20333, 'month', 'now'));
    const done = await within(panel).findByRole('button', { name: '✓ Buffer funded' });
    expect(done.getAttribute('aria-disabled')).toBe('true');
  });

  it('stops a held Enter on Fund buffer', async () => {
    open();
    const panel = await select(BUFFER);
    const fund = await within(panel).findByRole('button', { name: 'Fund buffer: $203.33' });
    expect(fireEvent.keyDown(fund, { key: 'Enter', repeat: true })).toBe(false);
  });

  it('reads Nothing to fund, with no tick, in a month whose Needed is zero', async () => {
    for (const id of ['groceries', 'fuel', 'eating', 'cleaner']) hideHolding(id);
    open();
    const panel = await select(BUFFER);
    const button = await within(panel).findByRole('button', { name: 'Nothing to fund' });
    expect(button.getAttribute('aria-disabled')).toBe('true');
    expect(within(panel).queryByText(/✓/)).toBeNull();
  });

  it('is inert on a month still loading behind it', async () => {
    const spy = vi.spyOn(home(), 'setAllocation');
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().getBudget.bind(home());
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => { if (m === '2027-01') await held; return original(m, s, mode); });
    open();
    const panel = await select(BUFFER);
    await within(panel).findByRole('button', { name: 'Fund buffer: $203.33' });
    fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
    const button = await within(panel).findByRole('button', { name: 'Fund buffer: $203.33' });
    await waitFor(() => expect(button.getAttribute('aria-disabled')).toBe('true'));
    fireEvent.click(button);
    expect(spy).not.toHaveBeenCalled();
    release();
  });

  it('folds where the money comes from, closed, with its total on the closed line', async () => {
    open();
    const panel = await select(BUFFER);
    const fold = (await within(panel).findByText('Where it comes from')).closest('details') as HTMLDetailsElement;
    expect(fold.open).toBe(false);
    expect(fold.querySelector('summary')?.textContent).toBe('Where it comes from$203.33');
    const rows = Array.from(fold.querySelectorAll('tbody tr')).map((r) => Array.from(r.children).map((td) => td.textContent));
    expect(rows).toEqual([
      ['Groceries', '$1,733.33', '$1,600.00', '$133.33'], ['Fuel', '$303.33', '$280.00', '$23.33'],
      ['Eating out', '$346.67', '$320.00', '$26.67'], ['Cleaner', '$260.00', '$240.00', '$20.00'],
    ]);
    expect(fold.querySelector('tfoot')).toBeNull();
  });

  it('shows the months ahead from what it holds, and the lowest it reaches', async () => {
    open();
    const panel = await select(BUFFER);
    const table = (await within(panel).findByRole('heading', { name: 'The months ahead' })).parentElement?.querySelector('table.run') as HTMLTableElement;
    const rows = Array.from(table.querySelectorAll('tbody tr')).map((r) => Array.from(r.children).map((td) => td.textContent));
    expect(rows).toHaveLength(13);
    expect(rows.slice(0, 3)).toEqual([['Now', '', '$1,700.00'], ['Dec 2026', '+$203.33', '$1,903.33'], ['Jan 2027', '−$406.67', '$1,496.66']]);
    expect(table.querySelectorAll('tbody tr.long')).toHaveLength(4);
    expect(within(panel).getByText('December 2026 to November 2027, if each short month is funded and each long month released.')).toBeTruthy();
    expect(panel.querySelector('.verdict.ok')?.textContent).toBe('Never below $1,496.63 (October 2027).');
  });

  it('says when it falls short in a month ahead', async () => {
    bufferIs((b) => (b ? { ...b, lowestCents: -2837, lowestMonth: '2027-10' } : b));
    open();
    const panel = await select(BUFFER);
    expect((await within(panel).findByText('Short by $28.37 in October 2027.')).className).toBe('verdict short');
  });
});

describe('the buffer’s panel in a long month', () => {
  it('releases the server’s allocation with the ordinary PUT, then reads Nothing to release, with no tick', async () => {
    const spy = vi.spyOn(home(), 'setAllocation');
    open('2027-01');
    const panel = await select(BUFFER);
    expect(panel.querySelector('.buffig.draw')?.textContent).toMatch(/^January draws\$406\.67/);
    expect(within(panel).getByText('Goes back to Unallocated.')).toBeTruthy();
    const release = await within(panel).findByRole('button', { name: 'Release $406.67' });
    // A held Enter repeats; the repeat is stopped, so it can never press it again.
    expect(fireEvent.keyDown(release, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(release);
    await waitFor(() => expect(spy).toHaveBeenCalledWith('2027-01', 'monthly-buffer', -40667, 'month', 'now'));
    const done = await within(panel).findByRole('button', { name: 'Nothing to release' });
    expect(done.getAttribute('aria-disabled')).toBe('true');
    expect(done.textContent).not.toContain('✓');
    expect(within(panel).getByText('Nothing more to release this month.')).toBeTruthy();
    fireEvent.click(done);
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('says there is nothing to release, in neutral words, when the buffer holds nothing', async () => {
    await home().moveMoney('2026-12', { fromCategoryId: 'monthly-buffer', toCategoryId: null, amountCents: 170000 });
    open('2027-01');
    const panel = await select(BUFFER);
    const button = await within(panel).findByRole('button', { name: 'Nothing to release' });
    expect(button.getAttribute('aria-disabled')).toBe('true');
    expect(within(panel).getByText('The buffer has nothing to spare for this month.')).toBeTruthy();
    expect(within(panel).queryByText(/✓/)).toBeNull();
  });

  it('says later months need what it holds when a later month caps the release at nothing', async () => {
    await home().setAllocation('2027-04', 'monthly-buffer', -170000);
    open('2027-01');
    const panel = await select(BUFFER);
    expect(await within(panel).findByRole('button', { name: 'Nothing to release' })).toBeTruthy();
    expect(within(panel).getByText('Later months need what it holds.')).toBeTruthy();
  });

  it('shows the button alone when part was released before and nothing caps the rest', async () => {
    // 200.00 released by hand earlier: the allocation is already below zero, and the rest, 206.67, can all go now.
    await home().setAllocation('2027-01', 'monthly-buffer', -20000);
    open('2027-01');
    const panel = await select(BUFFER);
    expect(await within(panel).findByRole('button', { name: 'Release $206.67' })).toBeTruthy();
    expect(within(panel).queryByText(/can be released|Later months|all the buffer holds/)).toBeNull();
  });

  it('says only part can be released, and that later months need the rest, when a later month caps it', async () => {
    // April takes 1,500.00 out, so from January to April the lowest it holds is 200.00; January holds 1,700.00.
    await home().setAllocation('2027-04', 'monthly-buffer', -150000);
    open('2027-01');
    const panel = await select(BUFFER);
    expect(await within(panel).findByRole('button', { name: 'Release $200.00' })).toBeTruthy();
    expect(within(panel).getByText('Only $200.00 can be released now. Later months need the rest.')).toBeTruthy();
  });

  it('says only part can be released, and that it is all the buffer holds, when it is short of money', async () => {
    await home().moveMoney('2026-12', { fromCategoryId: 'monthly-buffer', toCategoryId: null, amountCents: 150000 });
    open('2027-01');
    const panel = await select(BUFFER);
    expect(await within(panel).findByRole('button', { name: 'Release $200.00' })).toBeTruthy();
    expect(within(panel).getByText('Only $200.00 can be released now. That is all the buffer holds.')).toBeTruthy();
  });

  it('is inert on a month still loading behind it', async () => {
    const spy = vi.spyOn(home(), 'setAllocation');
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().getBudget.bind(home());
    vi.spyOn(home(), 'getBudget').mockImplementation(async (m, s, mode) => { if (m === '2027-02') await held; return original(m, s, mode); });
    open('2027-01');
    const panel = await select(BUFFER);
    await within(panel).findByRole('button', { name: 'Release $406.67' });
    fireEvent.click(screen.getByRole('button', { name: 'Next month' }));
    const button = await within(panel).findByRole('button', { name: 'Release $406.67' });
    await waitFor(() => expect(button.getAttribute('aria-disabled')).toBe('true'));
    fireEvent.click(button);
    expect(spy).not.toHaveBeenCalled();
    release();
  });

  it('folds where the money goes, closed, with the total drawn', async () => {
    open('2027-01');
    const panel = await select(BUFFER);
    const fold = (await within(panel).findByText('Where it goes')).closest('details') as HTMLDetailsElement;
    expect(fold.open).toBe(false);
    expect(fold.querySelector('summary')?.textContent).toBe('Where it goes$406.67');
  });

  it('shows no shortfall line while it holds enough', async () => {
    open('2027-01');
    const panel = await select(BUFFER);
    await within(panel).findByRole('button', { name: /^Release/ });
    expect(within(panel).queryByText(/can be released/)).toBeNull();
  });
});

describe('a nominated category that is not in effect', () => {
  const words: [BufferNotInEffect, string][] = [
    ['hidden', 'The buffer is not in effect: Household is hidden. Show it, or choose another in Budget settings.'],
    ['hasItems', 'The buffer is not in effect: Household holds line items. Choose another in Budget settings.'],
    ['notNormal', 'The buffer is not in effect: Household is a payment category. Choose another in Budget settings.'],
    ['hasNeed', 'The buffer is not in effect: Household has a Needed amount or a need by a date. Remove it, or choose another in Budget settings.'],
    ['several', 'The buffer is not in effect: more than one category is set as the buffer. Choose one in Budget settings.'],
  ];
  for (const [word, text] of words) {
    it(`says why in plain words: ${word}`, async () => {
      bufferIs(() => ({
        categoryId: 'household', inEffect: false, notInEffect: word, monthCents: null, parts: [], releaseCents: null, releaseSetToCents: null,
        holdsCents: null, outlook: [], lowestCents: null, lowestMonth: null,
      }));
      open();
      const panel = await select('Household');
      const note = await within(panel).findByText(text);
      expect(note.querySelectorAll('button')).toHaveLength(0);
      expect(note.textContent).not.toMatch(/\$/);
      expect(panel.querySelector('.buffig')).toBeNull();
    });
  }
});

describe('the buffer and the row menu', () => {
  it('offers Set Needs on the buffer only as the server’s refusal', async () => {
    open();
    fireEvent.contextMenu(await nameCell(BUFFER));
    const item = await screen.findByRole('menuitem', { name: /Set Needs/ });
    expect(item.getAttribute('aria-disabled')).toBe('true');
    expect(item.getAttribute('title')).toBe('Monthly buffer is the monthly buffer, so it takes no Needed amount.');
  });

  it('still opens the move box from the buffer’s Available figure and its menu', async () => {
    open();
    await select(BUFFER);
    fireEvent.click(screen.getAllByRole('button', { name: /^Move money out of Monthly buffer/ })[0] as HTMLElement);
    expect(await screen.findByRole('dialog', { name: 'Move' })).toBeTruthy();
  });
});
