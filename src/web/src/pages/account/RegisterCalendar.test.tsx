import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import { numericDate, toIso } from '../../dates';
import { today } from '../../clock';

// The Date box (owner, 1 December 2026; mockups/register.html): a text box with the register's own calendar, Monday
// first, opening when Date gets the focus. Arrows move a day or a week, Page Up and Page Down a month, Enter takes the day
// and moves to Payee, Escape closes it; + and - step a day. A date that cannot be read is refused in the row, in plain
// words, and nothing is sent.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let writes: { method: string; args: unknown[] }[] = [];
function recording(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (!['createTransaction', 'updateTransaction'].includes(k) || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => { writes.push({ method: k, args }); return (fn as (...a: unknown[]) => unknown).apply(t, args); };
          },
        });
      };
    },
  });
}

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); writes = []; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const ready = () => waitFor(() => expect(document.querySelector('td[title="Living: Fuel"]')).toBeTruthy());
const rowOf = async (label: RegExp) => (await screen.findByRole('checkbox', { name: label })).closest('tr') as HTMLTableRowElement;
const key = (el: Element, k: string, init: KeyboardEventInit = {}) => fireEvent.keyDown(el, { key: k, ...init });
const calendarOf = (box: HTMLElement) => document.getElementById(box.getAttribute('aria-controls') ?? '');
const active = (box: HTMLElement) => document.getElementById(box.getAttribute('aria-activedescendant') ?? '')?.getAttribute('data-day');
/** Opens Corner Fruit Shop (8 December 2026) on its Date box. */
async function openOnDate() {
  open();
  const row = await rowOf(/^Select Corner Fruit Shop/);
  fireEvent.click(row.cells[1] as HTMLElement);
  fireEvent.click(row.cells[1] as HTMLElement);
  const date = await screen.findByRole('combobox', { name: /^Date, Corner Fruit Shop/ });
  await waitFor(() => expect(document.activeElement).toBe(date));
  return date as HTMLInputElement;
}

describe('the Date box', () => {
  it('is a text box showing dd/mm/yyyy, whose calendar opens when it gets the focus, Monday first', async () => {
    const date = await openOnDate();
    expect(date.type).toBe('text');
    expect(date.value).toBe('08/12/2026');
    expect(date.getAttribute('aria-haspopup')).toBe('dialog');
    expect(date.getAttribute('aria-expanded')).toBe('true');
    const cal = calendarOf(date) as HTMLElement;
    expect(cal.getAttribute('role')).toBe('dialog');
    expect(within(cal).getByRole('grid')).toBeTruthy();
    expect([...cal.querySelectorAll('th')].map((th) => th.textContent)).toEqual(['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su']);
    expect(cal.textContent).toContain('December 2026');
    expect(active(date)).toBe('2026-12-08');
    expect(cal.querySelector('[aria-selected="true"]')?.getAttribute('data-day')).toBe('2026-12-08');
  });

  it('does not open its calendar when the row opens on another box', async () => {
    open();
    await ready();
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    const date = await screen.findByRole('combobox', { name: /^Date, new transaction/ });
    expect(date.getAttribute('aria-expanded')).toBe('false');
    expect((date as HTMLInputElement).value).toBe(numericDate(today()));
  });

  it('moves a day with Left and Right, a week with Up and Down, a month with Page Up and Page Down; Enter takes it and moves to Payee', async () => {
    const date = await openOnDate();
    key(date, 'ArrowRight');
    expect(active(date)).toBe('2026-12-09');
    key(date, 'ArrowDown');
    expect(active(date)).toBe('2026-12-16');
    key(date, 'ArrowUp');
    key(date, 'ArrowLeft');
    key(date, 'ArrowLeft');
    expect(active(date)).toBe('2026-12-07');
    key(date, 'PageDown');
    expect(active(date)).toBe('2027-01-07');
    expect(calendarOf(date)?.textContent).toContain('January 2027');
    key(date, 'PageUp');
    key(date, 'PageUp');
    expect(active(date)).toBe('2026-11-07');
    key(date, 'Enter');
    expect(date.value).toBe('07/11/2026');
    expect(date.getAttribute('aria-expanded')).toBe('false');
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Payee, Corner Fruit Shop/));
    expect(writes).toHaveLength(0);
  });

  it('closes with Escape, keeping the focus and the date', async () => {
    const date = await openOnDate();
    key(date, 'ArrowRight');
    key(date, 'Escape');
    expect(date.getAttribute('aria-expanded')).toBe('false');
    expect(date.value).toBe('08/12/2026');
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
  });

  it('takes a click on a day', async () => {
    const date = await openOnDate();
    const cal = calendarOf(date) as HTMLElement;
    fireEvent.mouseDown(cal.querySelector('[data-day="2026-12-20"]') as HTMLElement);
    fireEvent.click(cal.querySelector('[data-day="2026-12-20"]') as HTMLElement);
    expect(date.value).toBe('20/12/2026');
  });

  it('follows what is typed, dd/mm in today\'s year', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '28/11' } });
    expect(active(date)).toBe(`${today().getFullYear()}-11-28`);
  });

  it('steps a day with + and -, as keys and as typed characters', async () => {
    const date = await openOnDate();
    key(date, '+');
    expect(date.value).toBe('09/12/2026');
    key(date, '-');
    key(date, '-');
    expect(date.value).toBe('07/12/2026');
    expect(active(date)).toBe('2026-12-07');
    // An on-screen keyboard sends no key: the character arrives in the box, and is taken out again.
    fireEvent.input(date, { target: { value: '07/12/2026+' }, inputType: 'insertText', data: '+' });
    expect(date.value).toBe('08/12/2026');
    key(date, 'Escape');
    fireEvent.input(date, { target: { value: '08/12/2026-' }, inputType: 'insertText', data: '-' });
    expect(date.value).toBe('07/12/2026');
  });

  it('saves the date typed', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '1/12/2026' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ date: '2026-12-01' });
  });

  it('refuses a date it cannot read in plain words, sending nothing', async () => {
    const date = await openOnDate();
    for (const bad of ['31/11/2026', '01/01/3000', 'soon']) {
      fireEvent.change(date, { target: { value: bad } });
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      expect((await screen.findByRole('alert')).textContent).toBe('Enter the date as dd/mm/yyyy, for example 28/11/2026.');
    }
    expect(writes).toHaveLength(0);
    // The box keeps what was typed: nothing replaced it.
    expect(date.value).toBe('soon');
  });
});

/** Types into the box a character at a time, as a keyboard does: a key the box handles (preventDefault) inserts nothing. */
function typeIn(box: HTMLInputElement, text: string) {
  for (const ch of text) {
    if (!fireEvent.keyDown(box, { key: ch })) continue;
    fireEvent.input(box, { target: { value: box.value + ch }, inputType: 'insertText', data: ch });
  }
}

// Enter takes the calendar's day only when it reflects the box (empty, or its whole text reads as that day), or the day
// was moved there by an arrow, Page key or click since the text was last edited. Text the box cannot read is refused in
// the row and stays as typed, the focus stays in Date, and nothing is sent.
describe('Enter in the Date box', () => {
  const refused = async (date: HTMLInputElement, text: string) => {
    expect((await screen.findByRole('alert')).textContent).toBe('Enter the date as dd/mm/yyyy, for example 28/11/2026.');
    expect(date.value).toBe(text);
    expect(document.activeElement).toBe(date);
    expect(writes).toHaveLength(0);
  };

  it('refuses a two-digit year rather than store a day of this year', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '' } });
    typeIn(date, '5/12/25');
    key(date, 'Enter');
    await refused(date, '5/12/25');
  });

  it('refuses a day the month does not have rather than store the last day it could read', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '' } });
    typeIn(date, '31/11');
    key(date, 'Enter');
    await refused(date, '31/11');
  });

  it('refuses unreadable text with the calendar closed, too', async () => {
    const date = await openOnDate();
    key(date, 'Escape');
    fireEvent.change(date, { target: { value: '5/12/25' } });
    key(date, 'Enter');
    await refused(date, '5/12/25');
  });

  it('reads 28-11-2026 typed with dashes as that day, not as steps back', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '' } });
    typeIn(date, '28-11-2026');
    expect(date.value).toBe('28-11-2026');
    expect(active(date)).toBe('2026-11-28');
    key(date, 'Enter');
    expect(date.value).toBe('28/11/2026');
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Payee, Corner Fruit Shop/));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ date: '2026-11-28' });
  });

  it('reads dots as separators and takes the day typed', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '' } });
    typeIn(date, '3.12.2026');
    key(date, 'Enter');
    expect(date.value).toBe('03/12/2026');
  });

  it('takes the day an arrow moved to after typing', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '5/12/25' } });
    key(date, 'ArrowRight');
    key(date, 'Enter');
    expect(date.value).toBe('09/12/2026');
  });

  it('takes today on an empty box, the day the open calendar marks, and moves to Payee', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '' } });
    expect(active(date)).toBe(toIso(today()));
    key(date, 'Enter');
    expect(date.value).toBe(numericDate(today()));
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Payee, Corner Fruit Shop/));
  });

  it('takes today on an empty box with the calendar closed too, and moves to Payee', async () => {
    const date = await openOnDate();
    key(date, 'Escape');
    fireEvent.change(date, { target: { value: '' } });
    expect(date.getAttribute('aria-expanded')).toBe('false');
    expect(key(date, 'Enter')).toBe(false);
    expect(date.value).toBe(numericDate(today()));
    expect(screen.queryByRole('alert')).toBeNull();
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toMatch(/^Payee, Corner Fruit Shop/));
    expect(writes).toHaveLength(0);
  });

  it('types + and - as characters while the text is not yet a whole date, and steps a whole one', async () => {
    const date = await openOnDate();
    fireEvent.change(date, { target: { value: '' } });
    typeIn(date, '28-');
    expect(date.value).toBe('28-');
    fireEvent.change(date, { target: { value: '28/11' } });
    typeIn(date, '+');
    expect(date.value).toBe('28/11+');
    fireEvent.change(date, { target: { value: '28/11/2026' } });
    typeIn(date, '+');
    expect(date.value).toBe('29/11/2026');
    fireEvent.change(date, { target: { value: '' } });
    typeIn(date, '-');
    expect(date.value).toBe(numericDate(new Date(today().getFullYear(), today().getMonth(), today().getDate() - 1)));
  });
});
