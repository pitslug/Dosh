import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { Register, RegisterQuery } from '../../api/types';
import { ApiError } from '../../api/api';

// The account register's own list after a write (owner, 3 December 2026): a read begun before a write never lands as
// current, and rows borrowed from the last read while a new one loads cannot be acted on.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let writes: { method: string; args: unknown[] }[] = [];
let writeHold: Promise<void> | null = null;
let register: (accountId: string, q: RegisterQuery, real: () => Promise<Register>) => Promise<Register> = (_a, _q, real) => real();
const WRITES = new Set(['createTransaction', 'updateTransaction', 'bulkTransactions']);

function recording(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k] as (...a: unknown[]) => Promise<unknown>;
            if (k === 'getRegister') return (id: string, q: RegisterQuery) => register(id, q, () => fn.call(t, id, q) as Promise<Register>);
            if (!WRITES.has(k) || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => {
              writes.push({ method: k, args });
              const hold = writeHold;
              return hold ? hold.then(() => fn.apply(t, args)) : fn.apply(t, args);
            };
          },
        });
      };
    },
  });
}

let qc: QueryClient;
function open(staleTime = 0) {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); writes = []; writeHold = null; register = (_a, _q, real) => real(); server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const gate = () => { let open = () => {}; const p = new Promise<void>((r) => { open = r; }); return { p, open }; };
/** The first read with a date range is held after it has taken the server's answer. */
const holdRangedRead = (g: { p: Promise<void> }) => {
  let armed = true;
  register = async (_a, q, real) => {
    if (!armed || !q.from) return real();
    armed = false;
    const early = await real();
    await g.p;
    return early;
  };
};
const rowOf = (name: RegExp) => (screen.getByRole('checkbox', { name }).closest('tr') as HTMLTableRowElement);
const settled = () => waitFor(() => expect(document.querySelector('.reg .scroll')?.getAttribute('aria-busy')).toBeNull());
const range = async (name: string) => {
  if (!screen.queryByRole('dialog', { name: 'Filter transactions' })) fireEvent.click(screen.getByRole('button', { name: /^Filter/ }));
  fireEvent.click(within(await screen.findByRole('dialog', { name: 'Filter transactions' })).getByRole('button', { name }));
};
const thisMonth = () => range('This month');
/** Changes Pier Fish and Chips' amount from $58.50 to $45.00 elsewhere, without a write from the page. */
const elsewhere = async () => {
  const b = server.api.forBudget(FIXTURE_BUDGET_ID);
  const id = (await b.getRegister('everyday', {})).transactions.find((t) => t.payeeName === 'Pier Fish and Chips')?.id ?? '';
  await b.updateTransaction(id, { amountCents: -4500 });
  writes = [];
};
const openNote = async () => {
  const cell = rowOf(/^Select Pier Fish and Chips/).cells[5] as HTMLElement;
  act(() => { fireEvent.click(cell); fireEvent.click(cell); });
  return screen.findByRole('textbox', { name: /^Note, Pier Fish and Chips/ });
};

describe('the account register after a write', () => {
  it('shows the written value though a read for a new date range began before the write', async () => {
    const read = gate(), write = gate();
    open();
    await screen.findByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const cell = rowOf(/^Select Pier Fish and Chips/).cells[4] as HTMLElement;
    act(() => { fireEvent.click(cell); fireEvent.click(cell); });
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Pier Fish and Chips/ }), { target: { value: 'Living: Groceries' } });
    writeHold = write.p;
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    holdRangedRead(read);
    await thisMonth();
    writeHold = null;
    await act(async () => { write.open(); });
    await new Promise((r) => setTimeout(r, 150));
    await act(async () => { read.open(); });
    await settled();
    await waitFor(() => expect(rowOf(/^Select Pier Fish and Chips/).cells[4]?.textContent).toBe('Living: Groceries'));
  });

  it('keeps borrowed rows inert while a new range loads, and live once it lands', async () => {
    const read = gate();
    open();
    await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ });
    await settled();
    holdRangedRead(read);
    await thisMonth();
    await waitFor(() => expect(document.querySelector('.reg .scroll')?.getAttribute('aria-busy')).toBe('true'));
    const tick = () => within(rowOf(/^Select Corner Fruit Shop/)).getByRole('button', { name: /^Entered, not at the bank yet/ });
    fireEvent.click(tick());
    fireEvent.keyDown(window, { key: 'Escape' });
    fireEvent.click(rowOf(/^Select Corner Fruit Shop/).cells[2] as HTMLElement);
    fireEvent.keyDown(window, { key: 'c' });
    await new Promise((r) => setTimeout(r, 150));
    expect(writes).toHaveLength(0);
    await act(async () => { read.open(); });
    await settled();
    fireEvent.click(tick());
    await waitFor(() => expect(writes).toHaveLength(1));
  });
});

describe('an open row in the account register', () => {
  it('sends only what was changed, whatever a refresh lands underneath it', async () => {
    open();
    await screen.findByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const note = await openNote();
    await elsewhere();
    await act(async () => { await qc.invalidateQueries(); });
    await settled();
    fireEvent.change(note, { target: { value: 'Friday tea' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ memo: 'Friday tea' });
  });

  it('sends only what was changed when a new date range lands underneath it', async () => {
    open();
    await screen.findByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const note = await openNote();
    await elsewhere();
    await thisMonth();
    await settled();
    fireEvent.change(note, { target: { value: 'Friday tea' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ memo: 'Friday tea' });
  });
});

describe('rows of a cached, fresh account', () => {
  it('stay live during the refresh after a write, so a second tick is sent too (production stale time)', async () => {
    const read = gate();
    open(30_000);
    await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ });
    await settled();
    // To another account and back within the stale time: the register comes from the cache, fresh, and is not read again.
    fireEvent.click(screen.getByRole('link', { name: 'Bills account' }));
    await screen.findByRole('heading', { name: 'Bills account' });
    fireEvent.click(screen.getByRole('link', { name: 'Everyday' }));
    await screen.findByRole('checkbox', { name: /^Select Corner Fruit Shop/ });
    await settled();
    let armed = true;
    register = async (_a, _q, real) => { if (!armed) return real(); armed = false; const early = await real(); await read.p; return early; };
    const tick = (name: RegExp) => within(rowOf(name)).getByRole('button', { name: /^Entered, not at the bank yet/ });
    fireEvent.click(tick(/^Select Corner Fruit Shop/));
    await waitFor(() => expect(writes).toHaveLength(1));
    // The first tick's refresh is running (held): the rows on screen are this account's own, and a second tick is sent.
    await waitFor(() => expect(document.querySelector('.reg .scroll')?.getAttribute('aria-busy')).toBe('true'));
    fireEvent.click(tick(/^Select Southern Mobile/));
    await waitFor(() => expect(writes).toHaveLength(2));
    await act(async () => { read.open(); });
  });
});

describe('Unlock and edit', () => {
  it('opens a reconciled row at once on the box that was asked for', async () => {
    open();
    const grocer = (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ })).closest('tr') as HTMLTableRowElement;
    await settled();
    act(() => { fireEvent.click(grocer.cells[6] as HTMLElement); fireEvent.click(grocer.cells[6] as HTMLElement); });
    const out = await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ });
    await waitFor(() => expect(document.activeElement).toBe(out));
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('after Unlock and save closes the row and says the list could not be refreshed when the refresh fails', async () => {
    open();
    const grocer = (await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ })).closest('tr') as HTMLTableRowElement;
    await settled();
    act(() => { fireEvent.click(grocer.cells[6] as HTMLElement); fireEvent.click(grocer.cells[6] as HTMLElement); });
    fireEvent.change(await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }), { target: { value: '190.00' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const yes = within(await screen.findByRole('alertdialog', { name: 'Unlock and save?' })).getByRole('button', { name: 'Unlock and save' });
    register = async () => { throw new ApiError(500, 'The server could not answer.'); };
    fireEvent.click(yes);
    await waitFor(() => expect(screen.queryByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ })).toBeNull());
    expect((await screen.findByRole('alert')).textContent).toBe('The server could not answer.');
  });
});

describe('a refresh after a write that fails', () => {
  it('closes the saved row and says the list could not be refreshed, with Try again', async () => {
    open();
    await screen.findByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const note = await openNote();
    fireEvent.change(note, { target: { value: 'Friday tea' } });
    register = async () => { throw new ApiError(500, 'The server could not answer.'); };
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('textbox', { name: /^Note, Pier Fish and Chips/ })).toBeNull());
    expect((await screen.findByRole('alert')).textContent).toBe('The server could not answer.');
    register = (_a, _q, real) => real();
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
    expect(rowOf(/^Select Pier Fish and Chips/).cells[5]?.textContent).toBe('Friday tea');
  });
});
