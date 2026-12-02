import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { Register, RegisterQuery } from '../../api/types';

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

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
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
const thisMonth = async () => {
  fireEvent.click(screen.getByRole('button', { name: /^Filter/ }));
  fireEvent.click(within(await screen.findByRole('dialog', { name: 'Filter transactions' })).getByRole('button', { name: 'This month' }));
};

describe('the account register after a write', () => {
  it('shows the written value though a read for a new date range began before the write', async () => {
    const read = gate(), write = gate();
    open();
    await screen.findByRole('checkbox', { name: /^Select Pier Fish and Chips/ });
    await settled();
    const cell = rowOf(/^Select Pier Fish and Chips/).cells[3] as HTMLElement;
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
    await waitFor(() => expect(rowOf(/^Select Pier Fish and Chips/).cells[3]?.textContent).toBe('Living: Groceries'));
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
    fireEvent.click(rowOf(/^Select Corner Fruit Shop/).cells[1] as HTMLElement);
    fireEvent.keyDown(window, { key: 'c' });
    await new Promise((r) => setTimeout(r, 150));
    expect(writes).toHaveLength(0);
    await act(async () => { read.open(); });
    await settled();
    fireEvent.click(tick());
    await waitFor(() => expect(writes).toHaveLength(1));
  });
});
