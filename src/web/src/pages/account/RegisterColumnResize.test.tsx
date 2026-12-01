import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { registerColumnsKey } from '../../budgets/paths';

// The register's columns can be resized from the header (owner, 1 December 2026). jsdom has no layout, so a column's
// width is read from the custom property its header cell takes (`--col-*` on the table) and from storage.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(account = 'everyday') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const KEY = registerColumnsKey(FIXTURE_BUDGET_ID);
const stored = () => JSON.parse(localStorage.getItem(KEY) ?? 'null') as unknown;
const table = () => document.querySelector('.reg table') as HTMLTableElement;
const width = (id: string) => table().style.getPropertyValue(`--col-${id}`);
const handle = (name: string) => screen.findByRole('separator', { name: `Resize ${name} column` });
const key = (el: HTMLElement, k: string, shiftKey = false) => fireEvent.keyDown(el, { key: k, shiftKey });

describe('a column handle', () => {
  it('is a focusable vertical separator in the header for each resizable column, and none for Note, the box or the state', async () => {
    open();
    const date = await handle('Date');
    expect(date.getAttribute('aria-orientation')).toBe('vertical');
    expect(date.tabIndex).toBe(0);
    expect(date.closest('th')).toBeTruthy();
    expect(date.getAttribute('aria-valuemin')).toBe('132');
    expect(date.getAttribute('aria-valuemax')).toBe('640');
    expect(date.getAttribute('aria-valuenow')).toBe('132');
    expect(screen.getAllByRole('separator').map((s) => s.getAttribute('aria-label')))
      .toEqual(['Resize Date column', 'Resize Payee column', 'Resize Category column', 'Resize Out column', 'Resize In column', 'Resize Running total column']);
  });

  it('moves by 8 px on an arrow and 32 with Shift, stores the width on the budget\'s key, and stops at the floor', async () => {
    open();
    const date = await handle('Date');
    key(date, 'ArrowRight');
    expect(width('date')).toBe('140px');
    expect(date.getAttribute('aria-valuenow')).toBe('140');
    expect(stored()).toEqual({ date: 140 });
    key(date, 'ArrowRight', true);
    expect(stored()).toEqual({ date: 172 });
    // Back at its usual width (its floor) it is no longer stored, so Reset columns has nothing to do.
    key(date, 'ArrowLeft', true); key(date, 'ArrowLeft', true); key(date, 'ArrowLeft', true);
    expect(width('date')).toBe('');
    expect(date.getAttribute('aria-valuenow')).toBe('132');
    expect(stored()).toBeNull();
    key(date, 'ArrowRight'); key(date, 'Home');
    expect(stored()).toBeNull();
  });

  it('resets its column to the default on a double-click', async () => {
    localStorage.setItem(KEY, JSON.stringify({ date: 200, payee: 300 }));
    open();
    fireEvent.doubleClick(await handle('Date'));
    expect(width('date')).toBe('');
    expect(stored()).toEqual({ payee: 300 });
  });

  it('follows a drag live and stores the width only on release, without selecting a row', async () => {
    open();
    const out = await handle('Out');
    // jsdom has no PointerEvent, so pointer events are sent as mouse events of the pointer types (React reads clientX).
    const pointer = (type: string, clientX: number) => fireEvent(out, new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
    pointer('pointerdown', 500);
    pointer('pointermove', 540);
    expect(width('out')).toBe('152px');
    expect(stored()).toBeNull();
    pointer('pointerup', 540);
    expect(stored()).toEqual({ out: 152 });
    expect(document.querySelector('.reg tbody tr.cur')).toBeNull();
  });

  it('leaves the register\'s own keys alone while it has focus', async () => {
    open();
    const payee = await handle('Payee');
    payee.focus();
    for (const k of ['n', 'e', 'a', 'c', ' ', 'ArrowDown', '/']) key(payee, k);
    fireEvent.keyDown(payee, { key: 'z', ctrlKey: true });
    expect(screen.queryByRole('combobox', { name: /^Payee, new transaction/ })).toBeNull();
    expect(document.querySelector('.reg tbody tr.cur')).toBeNull();
    expect(document.activeElement).toBe(payee);
  });
});

describe('stored column widths', () => {
  it('are applied on load and shared by the budget\'s other registers', async () => {
    localStorage.setItem(KEY, JSON.stringify({ payee: 300, run: 150 }));
    open('bills');
    await waitFor(() => expect(width('payee')).toBe('300px'));
    expect(width('run')).toBe('150px');
    expect((await handle('Payee')).getAttribute('aria-valuenow')).toBe('300');
  });

  it('are ignored when out of range or not a number', async () => {
    localStorage.setItem(KEY, JSON.stringify({ date: 20, payee: 'wide', category: 1e9, out: 100 }));
    open();
    await handle('Date');
    expect(width('date')).toBe('');
    expect(width('payee')).toBe('');
    expect(width('category')).toBe('');
    expect(width('out')).toBe('100px');
  });

  it('belong to one budget: another budget\'s are never applied', async () => {
    localStorage.setItem(registerColumnsKey('b-trial'), JSON.stringify({ payee: 300 }));
    open();
    await handle('Payee');
    expect(width('payee')).toBe('');
  });
});

describe('Reset columns in the Filter window', () => {
  const openFilter = async () => {
    fireEvent.click(await screen.findByRole('button', { name: /^Filter/ }));
    return screen.findByRole('button', { name: 'Reset columns' });
  };

  it('is unavailable while every column is as it was', async () => {
    open();
    expect((await openFilter()).hasAttribute('disabled')).toBe(true);
  });

  it('clears every stored width', async () => {
    localStorage.setItem(KEY, JSON.stringify({ payee: 300, out: 100 }));
    open();
    const reset = await openFilter();
    expect(reset.hasAttribute('disabled')).toBe(false);
    fireEvent.click(reset);
    expect(width('payee')).toBe('');
    expect(width('out')).toBe('');
    expect(localStorage.getItem(KEY)).toBeNull();
    expect(reset.hasAttribute('disabled')).toBe(true);
  });
});
