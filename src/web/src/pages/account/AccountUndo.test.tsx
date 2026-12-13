import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { FixtureUndoAnswer } from '../../api/fixtures';

// The whole app against the invented server, fresh for each test (SPEC 4.14, web client).
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let undoAnswers: FixtureUndoAnswer[] = [];
/** Calls to hold: a test releases the held answer itself, to look at the page while it waits. */
const holds = new Map<string, Promise<void>>();

beforeEach(() => {
  sessionStorage.clear();
  undoAnswers = [];
  holds.clear();
  const real = createFixtureApi({ signedIn: true, undoAnswers });
  server.api = new Proxy(real, {
    get: (target, key: string) => key !== 'forBudget' ? (target as unknown as Record<string, unknown>)[key] : (id: string) => {
      const b = target.forBudget(id);
      return new Proxy(b, {
        get: (bt, k: string) => {
          const fn = (bt as unknown as Record<string, unknown>)[k];
          const held = holds.get(k);
          if (typeof fn !== 'function' || !held) return fn;
          return (...args: unknown[]) => held.then(() => (fn as (...a: unknown[]) => unknown).apply(bt, args));
        },
      });
    },
  }) as Api;
});
afterEach(() => { cleanup(); localStorage.clear(); });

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
const hold = (name: keyof BudgetApi) => {
  let release: () => void = () => undefined;
  holds.set(name, new Promise<void>((r) => { release = r; }));
  return () => { holds.delete(name); release(); };
};
describe('the register holds only real transactions (SPEC 4.15)', () => {
  it('shows no expected row, no matched note, and no legend sentence about them', async () => {
    open();
    await screen.findByText('Southern Mobile');
    expect(document.querySelector('tr.expected')).toBeNull();
    expect(screen.queryByText(/Expected (pay|from bill)/)).toBeNull();
    expect(screen.queryByText(/^Matches /)).toBeNull();
    expect(screen.queryByText(/Grey italic rows/)).toBeNull();
    expect(screen.queryByText(/Bold rows came from the bank/)).toBeNull();
  });
});

const undoButton = () => screen.getByRole('button', { name: 'Undo' });
const redoButton = () => screen.getByRole('button', { name: 'Redo' });
const enabled = (b: HTMLElement) => b.getAttribute('aria-disabled') !== 'true';
const toastText = () => document.getElementById('toast')?.textContent ?? '';
const fruitTick = () => screen.findByRole('button', { name: /^[^.]+\. Corner Fruit Shop$/ });
const LABEL = 'marked Corner Fruit Shop, $34.60 cleared';

/** Ticks Corner Fruit Shop and waits for its step to reach the Undo button. */
async function tickFruit() {
  fireEvent.click(await fruitTick());
  await waitFor(() => expect(undoButton().title).toBe(`Undo ${LABEL} (Ctrl+Z)`));
}
const fruitState = async () => (await fruitTick()).getAttribute('aria-label')?.split('.')[0];
const ctrl = (key: string, target: Element = document.body, extra: Partial<KeyboardEventInit> = {}) =>
  fireEvent.keyDown(target, { key, ctrlKey: true, ...extra });

describe('undo and redo on the account page', () => {
  it('start with nothing to undo or redo', async () => {
    open();
    await fruitTick();
    expect(enabled(undoButton())).toBe(false);
    expect(undoButton().title).toBe('Nothing to undo');
    expect(enabled(redoButton())).toBe(false);
    expect(redoButton().title).toBe('Nothing to redo');
  });

  it('undo a tick by button, redo it by Ctrl+Y, naming the step in the toast, and keep the focus where it was', async () => {
    open();
    await tickFruit();
    await waitFor(async () => expect(await fruitState()).toBe('Cleared'));
    undoButton().focus();
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe(`Undone: ${LABEL}`));
    await waitFor(async () => expect(await fruitState()).toBe('Not cleared'));
    expect(document.activeElement).toBe(undoButton());
    expect(redoButton().title).toBe(`Redo ${LABEL} (Ctrl+Y)`);
    ctrl('y');
    await waitFor(() => expect(toastText()).toBe(`Redone: ${LABEL}`));
    await waitFor(async () => expect(await fruitState()).toBe('Cleared'));
    // Ctrl+Shift+Z redoes too, once there is something to redo.
    ctrl('z');
    await waitFor(() => expect(enabled(redoButton())).toBe(true));
    ctrl('Z', document.body, { shiftKey: true });
    await waitFor(() => expect(toastText()).toBe(`Redone: ${LABEL}`));
  });

  it('take the keys while a row’s checkbox has the focus, but not in a text box, on a held key or under a dialog', async () => {
    open();
    await tickFruit();
    const search = screen.getByRole('searchbox', { name: 'Search' });
    ctrl('z', search);
    ctrl('z', document.body, { repeat: true });
    const veil = document.body.appendChild(Object.assign(document.createElement('div'), { className: 'veil' }));
    ctrl('z');
    veil.remove();
    await new Promise((r) => setTimeout(r, 150));
    expect(await fruitState()).toBe('Cleared');
    expect(enabled(undoButton())).toBe(true);

    const box = screen.getByRole('checkbox', { name: /^Select Corner Fruit Shop/ });
    box.focus();
    ctrl('z', box);
    await waitFor(() => expect(toastText()).toBe(`Undone: ${LABEL}`));
  });

  it('are disabled while a row is being edited', async () => {
    open();
    await tickFruit();
    fireEvent.click(screen.getByRole('button', { name: 'Add transaction' }));
    await waitFor(() => expect(undoButton().title).toBe('Save or cancel the row first'));
    expect(enabled(undoButton())).toBe(false);
    expect(enabled(redoButton())).toBe(false);
    expect(redoButton().title).toBe('Save or cancel the row first');
  });

  it('are disabled while a write from the page is waiting for its answer', async () => {
    open();
    await tickFruit();
    const release = hold('updateTransaction');
    fireEvent.click(await screen.findByRole('button', { name: /^[^.]+\. Southern Mobile$/ }));
    await waitFor(() => expect(enabled(undoButton())).toBe(false));
    ctrl('z');
    release();
    await waitFor(() => expect(undoButton().title).toBe('Undo marked Southern Mobile, $65.00 cleared (Ctrl+Z)'));
    expect(enabled(undoButton())).toBe(true);
    expect(toastText()).not.toContain('Undone');
  });

  it('are disabled while an undo is running', async () => {
    open();
    await tickFruit();
    const release = hold('undoStep');
    fireEvent.click(undoButton());
    await waitFor(() => expect(enabled(undoButton())).toBe(false));
    expect(enabled(redoButton())).toBe(false);
    release();
    await waitFor(() => expect(toastText()).toBe(`Undone: ${LABEL}`));
    expect(enabled(redoButton())).toBe(true);
  });

  for (const [code, detail] of [
    ['undo_step_gone', 'This can no longer be undone.'],
    ['undo_stale', 'This was changed afterwards, so it cannot be undone.'],
    ['undo_refused', 'This cannot be undone: something it used has since been deleted.'],
  ] as const) {
    it(`drop the step and show the server’s words on ${code}`, async () => {
      open();
      await tickFruit();
      undoAnswers.push(code);
      fireEvent.click(undoButton());
      await waitFor(() => expect(toastText()).toBe(detail));
      await waitFor(() => expect(undoButton().title).toBe('Nothing to undo'));
      expect(enabled(redoButton())).toBe(false);
    });
  }

  it('keep the step after any other refusal, showing its words', async () => {
    open();
    await tickFruit();
    undoAnswers.push('conflict');
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe('This change clashed with another change saved at the same time. Nothing was saved; try again.'));
    await waitFor(() => expect(enabled(undoButton())).toBe(true));
    expect(undoButton().title).toBe(`Undo ${LABEL} (Ctrl+Z)`);
  });

  it('keep the step when no answer came, and ask again on the next press', async () => {
    open();
    await tickFruit();
    undoAnswers.push('no-answer');
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe('Could not reach the server. Try again.'));
    await waitFor(() => expect(enabled(undoButton())).toBe(true));
    expect(undoButton().title).toBe(`Undo ${LABEL} (Ctrl+Z)`);
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe(`Undone: ${LABEL}`));
  });

  it('clear the selection, close the reconcile panel and make the step’s row current after an undo', async () => {
    open();
    await tickFruit();
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Reconcile' }));
    expect(await screen.findByRole('region', { name: 'Reconcile' })).toBeTruthy();
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe(`Undone: ${LABEL}`));
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Reconcile' })).toBeNull());
    expect(screen.queryByRole('toolbar', { name: 'Actions for selected transactions' })).toBeNull();
    await waitFor(() => expect(document.querySelector('tr.cur')?.textContent).toContain('Corner Fruit Shop'));
  });

  it('name each kind of write in its step: a reconcile, a bulk change and a delete', async () => {
    open();
    await fruitTick();
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Mark not cleared' }));
    await waitFor(() => expect(undoButton().title).toBe('Undo marked 2 not cleared (Ctrl+Z)'));
    await waitFor(() => expect(toastText()).toBe('2 marked not cleared'));

    fireEvent.click(screen.getByRole('button', { name: 'Reconcile' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Yes' }));
    await waitFor(() => expect(undoButton().title).toBe('Undo reconciled Everyday (Ctrl+Z)'));
    // A reconcile that succeeds closes the panel; the toast says it.
    await waitFor(() => expect(toastText()).toMatch(/^Everyday reconciled at \$[\d,]+\.\d\d$/));
    expect(screen.queryByRole('region', { name: 'Reconcile' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Clear selection' }));
    // Click to make the row current; Delete asks in the bar above the list (the edit row has no Delete since the row menu).
    const fruitRow = screen.getByRole('checkbox', { name: /^Select Corner Fruit Shop/ }).closest('tr') as HTMLElement;
    fireEvent.click(fruitRow);
    fireEvent.keyDown(document.body, { key: 'Delete' });
    fireEvent.click(await screen.findByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(undoButton().title).toBe('Undo deleted Corner Fruit Shop, $34.60 (Ctrl+Z)'));
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe('Undone: deleted Corner Fruit Shop, $34.60'));
    expect(await fruitTick()).toBeTruthy();
  });

  it('name a bulk delete that deleted one row as a single delete does, from the ids the server deleted', async () => {
    open();
    await fruitTick();
    // Two rows ticked, the current row one of them, so Delete acts on both.
    const fruit = screen.getByRole('checkbox', { name: /^Select Corner Fruit Shop/ });
    fireEvent.click(fruit.closest('tr') as HTMLElement);
    fireEvent.click(fruit);
    fireEvent.click(screen.getByRole('checkbox', { name: /^Select Pier Fish and Chips/ }));
    // Another device deletes Pier Fish and Chips meanwhile: the page still lists it, so both ids are sent and the server
    // deletes only Corner Fruit Shop.
    const rows = (await server.api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions;
    const pier = rows.find((t) => t.payeeName === 'Pier Fish and Chips');
    if (!pier) throw new Error('no Pier Fish and Chips in the fixtures');
    await server.api.forBudget(FIXTURE_BUDGET_ID).deleteTransaction(pier.id);
    fireEvent.keyDown(document.body, { key: 'Delete' });
    fireEvent.click(await screen.findByRole('button', { name: 'Yes, delete' }));
    // The bulk answer's own words: one deleted.
    await waitFor(() => expect(toastText()).toBe('1 deleted'));

    await waitFor(() => expect(undoButton().title).toBe('Undo deleted Corner Fruit Shop, $34.60 (Ctrl+Z)'));
  });

  it('write nothing to storage', async () => {
    open();
    await fruitTick();
    const before = { local: { ...localStorage }, session: { ...sessionStorage } };
    await tickFruit();
    fireEvent.click(undoButton());
    await waitFor(() => expect(toastText()).toBe(`Undone: ${LABEL}`));
    await act(() => new Promise((r) => setTimeout(r, 50)));
    expect({ ...localStorage }).toEqual(before.local);
    expect({ ...sessionStorage }).toEqual(before.session);
    expect(window.location.href).not.toContain('undo');
  });
});
