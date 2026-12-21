import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetMonth } from '../../api/types';
import { budgetViewKey } from '../../budgets/paths';

// The top of the budget page (SPEC 4.30, owner 15 December 2026): the figures above; the month, its grid and the table's
// controls below; the purple band in Plan only.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
let address = '';
function Address() {
  const l = useLocation();
  address = l.pathname + l.search;
  return null;
}

function open(search = '?month=2026-12', view: Record<string, string> = { mode: 'now', layout: 'list' }) {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify(view));
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget${search}`]}><App /><Address /></MemoryRouter>
    </QueryClientProvider>,
  );
}
const bar = () => screen.findByRole('region', { name: 'Month and view' });
const figures = () => screen.findByRole('region', { name: 'Headline figures' });
/** The month's name: a button in the page's heading, named by the full month. */
const nameButton = async (full: string) => within(await screen.findByRole('heading', { level: 1, name: full })).getByRole('button', { name: full });
const grid = () => screen.getByRole('dialog', { name: 'Choose a month' });
/** The stylesheet as on disk (Node's types are not in the client's build, hence the casts). */
async function tokensCss(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');
}
const key = (el: Element, k: string, init: Partial<KeyboardEventInit> = {}) => fireEvent.keyDown(el, { key: k, ...init });

describe('the month on the budget page', () => {
  it('shows the fixed short name and year, with the full month as its accessible name', async () => {
    open('?month=2026-09');
    const name = await nameButton('September 2026');
    // Never the browser's own short name ("Sept"): the fixed list.
    expect(within(name).getByText('Sep 2026').getAttribute('aria-hidden')).toBe('true');
    expect(name.getAttribute('aria-haspopup')).toBe('dialog');
    expect(name.getAttribute('aria-expanded')).toBe('false');
  });

  it('hangs This month under the name only when another month is on screen, moving nothing in the row', async () => {
    open('?month=2026-12');
    const line = (await nameButton('December 2026')).closest('.mline') as HTMLElement;
    expect(within(await bar()).queryByRole('button', { name: 'This month' })).toBeNull();
    const shape = [...line.children].map((c) => c.className);
    cleanup();
    open('?month=2026-11');
    const line2 = (await nameButton('November 2026')).closest('.mline') as HTMLElement;
    const back = within(line2).getByRole('button', { name: 'This month' });
    // Inside the name's own box, which keeps the row's children as they were.
    expect(back.parentElement?.classList.contains('mname')).toBe(true);
    expect([...line2.children].map((c) => c.className)).toEqual(shape);
    // The stylesheet takes it out of the row's flow.
    expect(await tokensCss()).toMatch(/\.mname > \.linkbtn \{ position: absolute;/);
    fireEvent.click(back);
    await waitFor(() => expect(address).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    // The button it was has gone; the focus goes to the next month's arrow.
    await waitFor(() => expect(document.activeElement).toBe(within(line2).getByRole('button', { name: 'Next month' })));
  });

  it('opens the month grid with the month on screen pressed, today’s month current, and only it in the tab order', async () => {
    open('?month=2026-11');
    const name = await nameButton('November 2026');
    fireEvent.click(name);
    const box = grid();
    expect(name.getAttribute('aria-expanded')).toBe('true');
    const months = within(box).getAllByRole('button').filter((b) => b.dataset.mp !== undefined);
    expect(months.map((b) => b.textContent)).toEqual(['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec']);
    expect(months.map((b) => b.getAttribute('aria-label'))[0]).toBe('January 2026');
    const nov = within(box).getByRole('button', { name: 'November 2026' });
    expect(nov.getAttribute('aria-pressed')).toBe('true');
    expect(within(box).getByRole('button', { name: 'December 2026' }).getAttribute('aria-current')).toBe('date');
    expect(months.filter((b) => b.tabIndex === 0)).toEqual([nov]);
    await waitFor(() => expect(document.activeElement).toBe(nov));
  });

  it('moves by the arrows, Page Up and Down, Home and End, crossing years, and every key it handles is prevented', async () => {
    open('?month=2026-12');
    fireEvent.click(await nameButton('December 2026'));
    const at = () => document.activeElement as HTMLElement;
    await waitFor(() => expect(at().getAttribute('aria-label')).toBe('December 2026'));
    const steps: [string, string][] = [
      ['ArrowRight', 'January 2027'], ['ArrowLeft', 'December 2026'], ['ArrowUp', 'August 2026'], ['ArrowDown', 'December 2026'],
      ['ArrowDown', 'April 2027'], ['PageUp', 'April 2026'], ['PageDown', 'April 2027'], ['Home', 'January 2027'], ['End', 'December 2027'],
    ];
    for (const [k, to] of steps) {
      expect(key(at(), k)).toBe(false);
      await waitFor(() => expect(at().getAttribute('aria-label')).toBe(to));
    }
    expect(within(grid()).getByText('2027')).toBeTruthy();
    // Moving is not choosing.
    expect(address).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
  });

  it('chooses with Enter: the address changes, the grid closes and the focus is back on the name', async () => {
    open('?month=2026-12');
    fireEvent.click(await nameButton('December 2026'));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('December 2026'));
    key(document.activeElement as Element, 'ArrowDown');
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('April 2027'));
    expect(key(document.activeElement as Element, 'Enter')).toBe(false);
    await waitFor(() => expect(address).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2027-04`));
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeNull();
    const name = await nameButton('April 2027');
    await waitFor(() => expect(document.activeElement).toBe(name));
    expect(name.getAttribute('aria-expanded')).toBe('false');
  });

  it('chooses with a click, and choosing today’s month leaves the month out of the address', async () => {
    open('?month=2026-10');
    fireEvent.click(await nameButton('October 2026'));
    fireEvent.click(within(grid()).getByRole('button', { name: 'December 2026' }));
    await waitFor(() => expect(address).toBe(`/b/${FIXTURE_BUDGET_ID}/budget`));
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'December 2026' })));
  });

  it('chooses nothing on a held key’s repeat', async () => {
    open('?month=2026-12');
    fireEvent.click(await nameButton('December 2026'));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('December 2026'));
    key(document.activeElement as Element, 'ArrowLeft');
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('November 2026'));
    expect(key(document.activeElement as Element, 'Enter', { repeat: true })).toBe(false);
    expect(key(document.activeElement as Element, ' ', { repeat: true })).toBe(false);
    expect(grid()).toBeTruthy();
    expect(address).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
  });

  it('closes on Escape with the focus back on the name, choosing nothing', async () => {
    open('?month=2026-12');
    const name = await nameButton('December 2026');
    fireEvent.click(name);
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('December 2026'));
    key(document.activeElement as Element, 'ArrowRight');
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('January 2027'));
    expect(key(document.activeElement as Element, 'Escape')).toBe(false);
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(name));
    expect(address).toBe(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
  });

  it('closes when the focus moves outside it, leaving the focus where it went', async () => {
    open('?month=2026-12');
    fireEvent.click(await nameButton('December 2026'));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('December 2026'));
    const plan = within(await bar()).getByRole('button', { name: 'Plan' });
    act(() => plan.focus());
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeNull();
    expect(document.activeElement).toBe(plan);
  });

  it('closes on a press outside, with the focus back on the name when the press lands on nothing that takes it', async () => {
    open('?month=2026-12');
    const name = await nameButton('December 2026');
    fireEvent.click(name);
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('December 2026'));
    fireEvent.mouseDown(within(await figures()).getByText('Funded ahead'));
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(name));
  });

  it('gives the name a box of fixed width, so neither arrow moves from month to month', async () => {
    expect(await tokensCss()).toMatch(/\.subbar \.mline h1 \{ margin: 0; width: 5\.2em; text-align: center;/);
  });

  it('still takes Escape after a press left the focus on nothing, and keeps the focus on a press on its unfocusable parts', async () => {
    open('?month=2026-12');
    const name = await nameButton('December 2026');
    fireEvent.click(name);
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('December 2026'));
    // A press on the year's figure keeps the focus on the month it was on.
    expect(fireEvent.mouseDown(within(grid()).getByText('2026'))).toBe(false);
    // Focus gone to nothing (a press jsdom cannot show): the grid stays open and Escape still closes it.
    act(() => (document.activeElement as HTMLElement).blur());
    expect(grid()).toBeTruthy();
    expect(fireEvent.keyDown(document.body, { key: 'Escape' })).toBe(false);
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(name));
  });

  it('takes Escape from This month while the grid is open', async () => {
    open('?month=2026-11');
    const name = await nameButton('November 2026');
    fireEvent.click(name);
    const back = within(await bar()).getByRole('button', { name: 'This month' });
    act(() => back.focus());
    expect(fireEvent.keyDown(back, { key: 'Escape' })).toBe(false);
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(name));
  });

  it('steps no year on a held Enter or Space on a year arrow', async () => {
    open('?month=2026-12');
    fireEvent.click(await nameButton('December 2026'));
    const next = within(grid()).getByRole('button', { name: 'Next year' });
    expect(fireEvent.keyDown(next, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(next, { key: ' ', repeat: true })).toBe(false);
  });

  it('keeps its years within 1900 to 2999', async () => {
    open('?month=1900-02');
    fireEvent.click(await nameButton('February 1900'));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('February 1900'));
    const back = within(grid()).getByRole('button', { name: 'Previous year' });
    expect(back.getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(back);
    expect(within(grid()).getByText('1900')).toBeTruthy();
    key(document.activeElement as Element, 'PageUp');
    key(document.activeElement as Element, 'ArrowUp');
    expect(document.activeElement?.getAttribute('aria-label')).toBe('February 1900');
    key(document.activeElement as Element, 'ArrowLeft');
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('January 1900'));
    key(document.activeElement as Element, 'ArrowLeft');
    expect(document.activeElement?.getAttribute('aria-label')).toBe('January 1900');
  });

  it('opens on the year of the month on screen, and the year arrows change the year', async () => {
    open('?month=2999-11');
    fireEvent.click(await nameButton('November 2999'));
    const next = within(grid()).getByRole('button', { name: 'Next year' });
    expect(next.getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(within(grid()).getByRole('button', { name: 'Previous year' }));
    expect(within(grid()).getByText('2998')).toBeTruthy();
    expect(within(grid()).getByRole('button', { name: 'November 2998' }).getAttribute('aria-pressed')).toBe('false');
  });
});

describe('the mode on the budget page', () => {
  // Plan belongs to the List alone (owner, 21 December 2026); the Runway and the Board are `PlanListOnly.test.tsx`'s.
  it('draws the purple band under the second row in Plan, in the List', async () => {
    open('?month=2026-12', { mode: 'plan', layout: 'list' });
    const second = await bar();
    const band = await waitFor(() => document.querySelector('.modebar') as HTMLElement);
    expect(band.textContent).toMatch(/^Plan: averaged figures\..*Pay \$[\d,]+, costs \$[\d,]+, left over \$[\d,−-]+ a month\.$/);
    expect(second.compareDocumentPosition(band) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    // Plan has no small line beside the month.
    expect(second.querySelector('.subline')?.textContent).toBe('');
  });

  it('draws no band in Now, and says the weeks counted beside the month, without the old words', async () => {
    open('?month=2026-12', { mode: 'now', layout: 'list' });
    const second = await bar();
    await screen.findAllByText('Groceries');
    expect(document.querySelector('.modebar')).toBeNull();
    expect(screen.queryByText(/Now: actual figures/)).toBeNull();
    expect(screen.queryByText(/until .* is paid/)).toBeNull();
    const line = second.querySelector('.subline') as HTMLElement;
    expect(line.textContent).toMatch(/^4 Fridays in December\./);
    const tip = within(line).getByRole('button', { name: 'About weeks counted' });
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.textContent)
      .toBe('Weekly and fortnightly needs count one week of money for each Friday: 4 weeks in December.');
  });
});

describe('the figures on the budget page', () => {
  it('show Days of cash from the read, with what it means behind its i', async () => {
    open('?month=2026-12');
    const head = await figures();
    const fact = (await within(head).findByText('Days of cash')).closest('.fact') as HTMLElement;
    const read = await home().getBudget('2026-12', 'month', 'now');
    const d = read.daysOfCash;
    if (!d) throw new Error('the fixtures should give a figure');
    expect(within(fact).getByText(`${d.days} days`)).toBeTruthy();
    expect(within(fact).getByText(/^at \$[\d,]+ a day$/)).toBeTruthy();
    const tip = within(fact).getByRole('button', { name: 'About days of cash' });
    expect(document.getElementById(tip.getAttribute('aria-controls') ?? '')?.textContent)
      .toBe('Cash held, less what you owe on cards, divided by what you spent a day on average over the last 90 days.');
  });

  it('show a dash and "Not enough spending yet" when the read has no Days of cash', async () => {
    const api = home();
    const real = api.getBudget.bind(api);
    vi.spyOn(api, 'getBudget').mockImplementation(async (...args) => ({ ...(await real(...args)), daysOfCash: null } as BudgetMonth));
    open('?month=2026-12');
    const head = await figures();
    const fact = (await within(head).findByText('Days of cash')).closest('.fact') as HTMLElement;
    await waitFor(() => expect(within(fact).getByText('Not enough spending yet')).toBeTruthy());
    expect(within(fact).getByText('—')).toBeTruthy();
  });

  it('keeps Undo and Redo named, as icons only, with titles saying what they would do', async () => {
    open('?month=2026-12');
    const second = await bar();
    const undo = within(second).getByRole('button', { name: 'Undo' });
    const redo = within(second).getByRole('button', { name: 'Redo' });
    expect(undo.textContent).toBe('');
    expect(redo.textContent).toBe('');
    expect(undo.title).toBe('Nothing to undo');
    expect(redo.title).toBe('Nothing to redo');
  });
});
