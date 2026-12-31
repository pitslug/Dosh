import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, createEvent, fireEvent, screen, waitFor } from '@testing-library/react';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// Up and Down on the budget page (owner, 1 January 2027; SPEC 4.46): the whole app against the invented server.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

type Layout = 'list' | 'runway' | 'board';
const drawn = () => [...document.querySelectorAll<HTMLElement>('[data-cat]')];
const ids = () => drawn().map((r) => r.dataset.cat);
const chosen = () => document.querySelector<HTMLElement>('.sel[data-cat]')?.dataset.cat ?? null;
async function open(layout: Layout = 'list') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ mode: 'now', layout }));
  openApp(`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`);
  await waitFor(() => expect(drawn().length).toBeGreaterThan(3));
}
const choose = (at: number) => { const row = drawn()[at] as HTMLElement; row.focus(); fireEvent.click(row, { detail: 1 }); expect(chosen()).toBe(ids()[at]); };
/** Presses a key where the focus is. True when the page kept it from the browser, so nothing scrolls. */
function press(key: string, extra: KeyboardEventInit = {}): boolean {
  const at = document.activeElement ?? document.body;
  const e = createEvent.keyDown(at, { key, ...extra });
  fireEvent(at, e);
  return e.defaultPrevented;
}

describe('Up and Down with a category chosen', () => {
  it.each<Layout>(['list', 'runway', 'board'])('choose the next and the one before on the %s, across groups, and take the focus along', async (layout) => {
    await open(layout);
    const all = ids();
    choose(0);
    for (let i = 1; i < all.length; i++) {
      expect(press('ArrowDown')).toBe(true);
      expect(chosen()).toBe(all[i]);
      expect(document.activeElement).toBe(drawn()[i]);
    }
    expect(press('ArrowUp')).toBe(true);
    expect(chosen()).toBe(all[all.length - 2]);
  });

  it('stay on the first and the last, and still do not scroll the page', async () => {
    await open();
    const all = ids();
    choose(0);
    expect(press('ArrowUp')).toBe(true);
    expect(chosen()).toBe(all[0]);
    choose(all.length - 1);
    expect(press('ArrowDown')).toBe(true);
    expect(chosen()).toBe(all.at(-1));
  });

  it('go on while held, and work from the category’s panel too', async () => {
    await open();
    choose(0);
    press('ArrowDown'); press('ArrowDown', { repeat: true });
    expect(chosen()).toBe(ids()[2]);
    screen.getByRole('button', { name: /Whole budget/ }).focus();
    press('ArrowDown');
    expect(chosen()).toBe(ids()[3]);
    expect(document.activeElement).toBe(drawn()[3]);
  });

  it('pass over the categories of a folded group', async () => {
    await open();
    const before = ids();
    const twist = screen.getAllByRole('button', { name: /^Hide categories in / })[1] as HTMLElement;
    fireEvent.click(twist);
    const after = ids();
    expect(after.length).toBeLessThan(before.length);
    choose(0);
    for (const id of after.slice(1)) { press('ArrowDown'); expect(chosen()).toBe(id); }
  });
});

describe('Up and Down when the chosen category is not drawn', () => {
  it('go on from its place: past a folded group either way, to the nearest one drawn', async () => {
    await open();
    choose(2);
    fireEvent.click(screen.getAllByRole('button', { name: /^Hide categories in / })[0] as HTMLElement);
    expect(chosen()).toBeNull();
    // It was in the first group, so there is nothing drawn above it.
    expect(press('ArrowUp')).toBe(true);
    expect(chosen()).toBeNull();
    expect(press('ArrowDown')).toBe(true);
    expect(chosen()).toBe(ids()[0]);
  });

  it('take a line item on the Board to its category or the next one', async () => {
    await open();
    const row = await waitFor(() => { const r = document.querySelector<HTMLElement>('tr.child[data-cat]'); expect(r).toBeTruthy(); return r as HTMLElement; });
    const before = ids(), parent = [...document.querySelectorAll<HTMLElement>('tr[data-cat]:not(.child)')].filter((r) => before.indexOf(r.dataset.cat) < before.indexOf(row.dataset.cat)).at(-1)?.dataset.cat;
    fireEvent.click(row, { detail: 1 });
    fireEvent.click(screen.getByRole('button', { name: 'Board' }));
    await waitFor(() => expect(document.querySelector('.tile')).toBeTruthy());
    expect(chosen()).toBeNull();
    expect(press('ArrowUp')).toBe(true);
    expect(chosen()).toBe(parent);
  });
});

describe('Up and Down are the browser’s own', () => {
  it('while nothing is chosen', async () => {
    await open();
    drawn()[1]?.focus();
    expect(press('ArrowDown')).toBe(false);
    expect(chosen()).toBeNull();
  });

  it('with Ctrl, Alt, Shift or Meta', async () => {
    await open();
    choose(1);
    for (const k of ['ctrlKey', 'altKey', 'shiftKey', 'metaKey']) expect(press('ArrowDown', { [k]: true })).toBe(false);
    expect(chosen()).toBe(ids()[1]);
  });

  it('in a box that is typed in', async () => {
    await open();
    const row = document.querySelector<HTMLElement>('[data-cat="groceries"]') as HTMLElement;
    fireEvent.click(row, { detail: 1 });
    fireEvent.click(row.querySelector('[data-alloc], td.num.hide-s button') as HTMLElement);
    const box = await waitFor(() => { const el = document.activeElement; expect(el).toBeInstanceOf(HTMLInputElement); return el as HTMLElement; });
    expect(press('ArrowDown')).toBe(false);
    expect(document.activeElement).toBe(box);
    expect(chosen()).toBe('groceries');
  });

  it('while a menu, a box or a window is open over the page', async () => {
    await open();
    choose(1);
    const row = drawn()[1] as HTMLElement;
    fireEvent.contextMenu(row);
    await screen.findByRole('menu');
    press('ArrowDown');
    expect(chosen()).toBe(ids()[1]);
    fireEvent.keyDown(document.activeElement as HTMLElement, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('menu')).toBeNull());
    // The keys left on the page itself while a box is open over it.
    const over = document.createElement('div');
    over.setAttribute('aria-modal', 'true');
    document.body.append(over);
    try {
      fireEvent.keyDown(document.body, { key: 'ArrowDown' });
      expect(chosen()).toBe(ids()[1]);
    } finally { over.remove(); }
    fireEvent.keyDown(document.body, { key: 'ArrowDown' });
    expect(chosen()).toBe(ids()[2]);
  });

  it('in the month grid', async () => {
    await open();
    choose(1);
    fireEvent.click(screen.getByRole('button', { name: /December 2026/ }));
    await screen.findByRole('dialog', { name: 'Choose a month' });
    press('ArrowDown');
    expect(chosen()).toBe(ids()[1]);
    // Still open with the focus back on the month's name.
    screen.getByRole('button', { name: /December 2026/ }).focus();
    expect(screen.queryByRole('dialog', { name: 'Choose a month' })).toBeTruthy();
    expect(press('ArrowDown')).toBe(false);
    expect(chosen()).toBe(ids()[1]);
  });

  it('in the accounts panel, its budget menu included', async () => {
    await open();
    choose(1);
    screen.getByRole('link', { name: /^All accounts/ }).focus();
    expect(press('ArrowDown')).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: /budget menu$/ }));
    // Open, with the focus on nothing.
    (document.activeElement as HTMLElement | null)?.blur();
    expect(document.querySelector('.budgetmenu')).toBeTruthy();
    expect(press('ArrowDown')).toBe(false);
    expect(chosen()).toBe(ids()[1]);
  });
});
