import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import type { Api, BudgetApi } from '../../api/api';
import { recording } from '../../testApi';

// A row the bank feed brought in names a provisional payee (SPEC 4.12), which neither payee list offers. The edit row still
// offers the row's own payee as an answer, so opening and saving the row never reads it as a new payee. The whole app against
// the invented server, fresh for each test; writes are recorded.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => (await import('../../testApi')).servedApi(importOriginal, server));

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { openApp } = await import('../../testApp');

interface Write { method: string; args: unknown[] }
let writes: Write[] = [];
const WRITES = new Set<keyof BudgetApi>(['createTransaction', 'updateTransaction', 'bulkTransactions']);

function open(account = 'everyday') {
  openApp(`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`);
}

let unrecorded: Api;
const RAW = 'INVENTED MART 5434 NOWHERE';
beforeEach(() => {
  sessionStorage.clear();
  writes = [];
  unrecorded = createFixtureApi({ signedIn: true, fedRows: [{ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date: '2026-12-08', amountCents: -1234, payeeName: RAW }] });
  server.api = recording(unrecorded, WRITES, (w) => writes.push(w));
});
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

describe('The edit row on a waiting row with a provisional payee', () => {
  it('opens with the payee as an answer and saves without naming a payee, and approving confirms it', async () => {
    expect((await budget().searchPayees('INVENTED MART')).map((p) => p.name)).not.toContain(RAW);
    const before = (await budget().listAllPayees()).length;
    open();
    await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    expect((payee as HTMLInputElement).value).toBe(RAW);
    expect(listOf(payee)).toContain(RAW);
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
    type(category, 'Living: Groceries');
    save();

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(at(writes, 0)).toMatchObject({ method: 'updateTransaction', args: [expect.any(String), { categoryId: 'groceries', approveIfReady: true }] });
    expect(at(writes, 0).args[1]).not.toHaveProperty('payeeName');
    expect(await screen.findByText('Saved and approved')).toBeTruthy();
    const t = await stored(RAW);
    expect([t.state, t.needsApproval]).toEqual(['cleared', false]);
    const after = (await budget().listAllPayees()).map((p) => p.name);
    expect(after).toContain(RAW);
    expect(after).toHaveLength(before + 1);
  });
});
