import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

// Save in the edit row on a row waiting for approval asks the server to approve it if it then has a category (owner,
// 1 December 2026: "If I edit an import row then click save, it should clear"). The quick category pick and the bulk bar
// never do. The whole app against the invented server, fresh for each test; writes are recorded.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

interface Write { method: string; args: unknown[] }
let writes: Write[] = [];
const WRITES = new Set(['createTransaction', 'updateTransaction', 'bulkTransactions']);

/**
 * Stands in for the server's `approvedNow` (SPEC 4.4), which the fixtures do not send yet: on the answer to a PATCH that
 * sent `approveIfReady` (sent only for a waiting row), true when the row came back no longer waiting. An answer that carries it is left as it is.
 */
function withApprovedNow(k: string, args: unknown[], answer: unknown): unknown {
  const body = args[1] as { approveIfReady?: boolean } | undefined;
  if (k !== 'updateTransaction' || !body?.approveIfReady) return answer;
  return (answer as Promise<{ needsApproval: boolean; approvedNow?: boolean | null }>).then((t) => (t.approvedNow == null ? { ...t, approvedNow: !t.needsApproval } : t));
}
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
            if (!WRITES.has(k) || typeof fn !== 'function') return fn;
            return (...args: unknown[]) => { writes.push({ method: k, args }); return withApprovedNow(k, args, (fn as (...a: unknown[]) => unknown).apply(t, args)); };
          },
        });
      };
    },
  });
}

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

let unrecorded: Api;
beforeEach(() => { sessionStorage.clear(); writes = []; unrecorded = createFixtureApi({ signedIn: true }); server.api = recording(unrecorded); });
afterEach(() => { cleanup(); localStorage.clear(); });

const budget = () => unrecorded.forBudget(FIXTURE_BUDGET_ID);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
/** Every answer the box's list offers (its labels, in order), opening the list if it is closed. */
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...new Set([...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? ''))];
};
const at = <T,>(xs: readonly T[], i: number): T => { const v = xs[i]; if (v === undefined) throw new Error(`nothing at ${i}`); return v; };
const save = () => fireEvent.click(screen.getByRole('button', { name: 'Save' }));
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLElement;
const clickTwice = async (name: RegExp) => { const row = await rowOf(name); fireEvent.click(row); fireEvent.click(row); };
const stored = async (payee: string) => {
  const t = (await budget().getRegister('everyday', {})).transactions.find((x) => x.payeeName === payee);
  if (!t) throw new Error(`no ${payee}`);
  return t;
};

describe('Save in the edit row', () => {
  it('on a row waiting for approval sends approveIfReady, and the row comes back approved once it has a category', async () => {
    open();
    await clickTwice(/^Select Harvest Lane Grocer, −\$167\.30/);
    const category = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
    type(category, 'Living: Groceries');
    save();

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0)).toMatchObject({ method: 'updateTransaction', args: [expect.any(String), { categoryId: 'groceries', approveIfReady: true }] });
    expect(await screen.findByText('Saved and approved')).toBeTruthy();
    const t = await stored('Harvest Lane Grocer');
    expect([t.state, t.needsApproval]).toEqual(['cleared', false]);
  });

  it('says Saved, not approved, when the server answers that this request did not approve the row', async () => {
    // The row was approved elsewhere first: the answer no longer waits, but approvedNow is false (SPEC 4.4).
    const real = budget().updateTransaction.bind(budget());
    vi.spyOn(budget(), 'updateTransaction').mockImplementation(async (id, body) => {
      await real(id, { ...body, approveIfReady: undefined } as typeof body);
      return { ...(await real(id, { state: 'cleared' })), approvedNow: false };
    });
    open();
    await clickTwice(/^Select Harvest Lane Grocer, −\$167\.30/);
    const category = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
    type(category, 'Living: Groceries');
    save();
    await waitFor(() => expect(writes).toHaveLength(1));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Saved'));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).title).toMatch(/^Undo changed Harvest Lane Grocer/));
  });

  it('with nothing changed on a waiting row still sends a request carrying only the flag', async () => {
    open();
    await clickTwice(/^Select Evergas, −\$171\.30/);
    await screen.findByRole('combobox', { name: /^Category, Evergas/ });
    save();

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ approveIfReady: true });
    await waitFor(async () => expect((await stored('Evergas')).needsApproval).toBe(false));
  });

  it('on a row entered by hand does not send the flag', async () => {
    open();
    await clickTwice(/^Select Corner Fruit Shop, −\$34\.60/);
    const memo = await screen.findByRole('textbox', { name: /^Note, Corner Fruit Shop/ });
    type(memo, 'apples');
    save();

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ memo: 'apples' });
  });
});

describe('the quick category pick and the bulk bar', () => {
  it('give a waiting row a category without approving it', async () => {
    open();
    const pick = await screen.findByRole('combobox', { name: 'Category for Harvest Lane Grocer' });
    // Rows draw before the categories query answers, and a change to a value the select does not offer yet sends nothing.
    await waitFor(() => expect(pick.querySelector('option[value="groceries"]')).not.toBeNull());
    fireEvent.change(pick, { target: { value: 'groceries' } });

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0).args[1]).toEqual({ categoryId: 'groceries' });
    await waitFor(async () => expect((await stored('Harvest Lane Grocer')).categoryId).toBe('groceries'));
    expect((await stored('Harvest Lane Grocer')).needsApproval).toBe(true);

    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select EFTPOS 4471 Bayside News/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'groceries' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));

    await waitFor(() => expect(writes).toHaveLength(2));
    expect(at(writes, 1)).toEqual({ method: 'bulkTransactions', args: [{ ids: [expect.any(String)], action: 'setCategory', categoryId: 'groceries' }] });
    await waitFor(async () => expect((await stored('EFTPOS 4471 Bayside News')).categoryId).toBe('groceries'));
    expect((await stored('EFTPOS 4471 Bayside News')).needsApproval).toBe(true);
  });
});
