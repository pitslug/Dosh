import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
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

// Every undo the page asks the server for, by step id.
let undoCalls: string[] = [];
function recordingUndo(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (k !== 'undoStep' || typeof fn !== 'function') return fn;
            return (id: string) => { undoCalls.push(id); return (fn as (id: string) => unknown).call(t, id); };
          },
        });
      };
    },
  });
}

beforeEach(() => { sessionStorage.clear(); undoCalls = []; server.api = recordingUndo(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const KEY = registerColumnsKey(FIXTURE_BUDGET_ID);
const stored = () => JSON.parse(localStorage.getItem(KEY) ?? 'null') as unknown;
const table = () => document.querySelector('.reg table') as HTMLTableElement;
const width = (id: string) => table().style.getPropertyValue(`--col-${id}`);
const handle = (name: string) => screen.findByRole('separator', { name: `Resize ${name} column` });
const key = (el: HTMLElement, k: string, shiftKey = false) => {
  const r = fireEvent.keyDown(el, { key: k, shiftKey });
  fireEvent.keyUp(el, { key: k, shiftKey });
  return r;
};

describe('a column handle', () => {
  it('is a focusable vertical separator in the header for each resizable column, and none for Note, the box or the state', async () => {
    open();
    const date = await handle('Date');
    expect(date.getAttribute('aria-orientation')).toBe('vertical');
    expect(date.tabIndex).toBe(0);
    expect(date.closest('th')).toBeTruthy();
    expect(date.getAttribute('aria-valuemin')).toBe('96');
    expect(date.getAttribute('aria-valuemax')).toBe('640');
    expect(date.getAttribute('aria-valuenow')).toBe('100');
    // The accounts panel's own handle is the page's, not the header's: only the header's are counted here.
    expect(screen.getAllByRole('separator').map((s) => s.getAttribute('aria-label')).filter((l) => l !== 'Resize the accounts panel'))
      .toEqual(['Resize Date column', 'Resize Payee column', 'Resize Category column', 'Resize Out column', 'Resize In column', 'Resize Running total column']);
  });

  it('moves by 8 px on an arrow and 32 with Shift, stores the width on the budget\'s key, and stops at the floor', async () => {
    open();
    const date = await handle('Date');
    key(date, 'ArrowRight');
    expect(width('date')).toBe('108px');
    expect(date.getAttribute('aria-valuenow')).toBe('108');
    expect(stored()).toEqual({ date: 108 });
    key(date, 'ArrowRight', true);
    expect(stored()).toEqual({ date: 140 });
    // Back at its usual width (100 px) it is no longer stored, so Reset columns has nothing to do.
    key(date, 'ArrowLeft', true); key(date, 'ArrowLeft');
    expect(width('date')).toBe('');
    expect(date.getAttribute('aria-valuenow')).toBe('100');
    expect(stored()).toBeNull();
    // Its floor (96 px, below its usual width) is a width of its own, and nothing goes below it.
    key(date, 'Home');
    expect(stored()).toEqual({ date: 96 });
    key(date, 'ArrowLeft', true);
    expect(stored()).toEqual({ date: 96 });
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

  it('leaves the register\'s own keys alone while it has focus, Ctrl+Z included while there is a step to undo', async () => {
    open();
    // A step to undo, so Ctrl+Z reaching the page would undo it.
    const tick = await screen.findByRole('button', { name: /^[^.]+\. Corner Fruit Shop$/ });
    fireEvent.click(tick);
    const undo = () => screen.getByRole('button', { name: 'Undo' });
    await waitFor(() => expect(undo().title).toBe('Undo marked Corner Fruit Shop, $34.60 cleared (Ctrl+Z)'));
    const fruit = async () => (await screen.findByRole('button', { name: /^[^.]+\. Corner Fruit Shop$/ })).getAttribute('aria-label')?.split('.')[0];
    await waitFor(async () => expect(await fruit()).toBe('Cleared by the bank'));

    // The tick made its row the current one; the handle's keys must not move it.
    const current = document.querySelector('.reg tbody tr.cur');
    expect(current?.textContent).toContain('Corner Fruit Shop');

    const payee = await handle('Payee');
    payee.focus();
    for (const k of ['n', 'e', 'a', 'c', ' ', 'ArrowDown', '/']) key(payee, k);
    // An undo asks the server in the same task as the key (useUndoControls), so no call recorded now means none was made.
    fireEvent.keyDown(payee, { key: 'z', ctrlKey: true });
    expect(undoCalls).toEqual([]);
    expect(await fruit()).toBe('Cleared by the bank');
    expect(undo().getAttribute('aria-disabled')).not.toBe('true');
    expect(screen.queryByRole('combobox', { name: /^Payee, new transaction/ })).toBeNull();
    expect(document.querySelector('.reg tbody tr.cur')?.textContent).toBe(current?.textContent);
    expect(document.activeElement).toBe(payee);

    // The probe is live: the same key from the page itself asks for the undo at once.
    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    expect(undoCalls).toHaveLength(1);
  });

  it('writes the width once, on key up, however long an arrow is held', async () => {
    open();
    const date = await handle('Date');
    const write = vi.spyOn(Storage.prototype, 'setItem');
    try {
      for (let i = 0; i < 5; i++) fireEvent.keyDown(date, { key: 'ArrowRight', repeat: i > 0 });
      expect(width('date')).toBe('140px');
      expect(write).not.toHaveBeenCalled();
      fireEvent.keyUp(date, { key: 'ArrowRight' });
      expect(write).toHaveBeenCalledTimes(1);
      expect(stored()).toEqual({ date: 140 });
    } finally { write.mockRestore(); }
  });

  it('ends a drag when the pointer capture is lost, so a later move without a press resizes nothing', async () => {
    open();
    const out = await handle('Out');
    const pointer = (type: string, clientX: number) => fireEvent(out, new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
    pointer('pointerdown', 500);
    pointer('pointermove', 540);
    pointer('lostpointercapture', 540);
    expect(stored()).toEqual({ out: 152 });
    pointer('pointermove', 600);
    expect(width('out')).toBe('152px');
    expect(stored()).toEqual({ out: 152 });
  });

  it('starts from the width on screen, not the stored one, when the two differ (Note hidden), and says so', async () => {
    // With Note hidden the other columns share its room, so a column is shown wider than its stored width.
    localStorage.setItem(KEY, JSON.stringify({ payee: 300 }));
    const real = HTMLElement.prototype.getBoundingClientRect;
    const spy = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      return this.tagName === 'TH' && this.querySelector('[aria-label="Resize Payee column"]') ? new DOMRect(0, 0, 360, 30) : real.call(this);
    });
    try {
      open();
      const payee = await handle('Payee');
      expect(payee.getAttribute('aria-valuenow')).toBe('360');
      const pointer = (type: string, clientX: number) => fireEvent(payee, new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
      pointer('pointerdown', 500);
      pointer('pointermove', 510);
      expect(width('payee')).toBe('370px');
      pointer('pointerup', 510);
      key(payee, 'ArrowRight');
      expect(stored()).toEqual({ payee: 368 });
    } finally {
      spy.mockRestore();
    }
  });
});

describe('a handle watching its column', () => {
  it('keeps one observer of its cell through a drag, rather than a new one on every move', async () => {
    let made = 0;
    class CountingObserver { constructor() { made++; } observe() {} unobserve() {} disconnect() {} }
    vi.stubGlobal('ResizeObserver', CountingObserver);
    try {
      open();
      const out = await handle('Out');
      const before = made;
      expect(before).toBeGreaterThan(0);
      const pointer = (type: string, clientX: number) => fireEvent(out, new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
      pointer('pointerdown', 500);
      for (const x of [510, 520, 530, 540, 550]) pointer('pointermove', x);
      pointer('pointerup', 550);
      expect(width('out')).toBe('162px');
      expect(made).toBe(before);
    } finally {
      vi.unstubAllGlobals();
    }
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
