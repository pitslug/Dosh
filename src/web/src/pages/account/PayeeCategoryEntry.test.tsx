import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

// The payee's category on waiting bank rows (SPEC 4.12, "The payee's category"): a row arriving on a known payee, or moved to one
// by a payee rule, already holds the category the edit row's fill would give, and the edit row's Suggested list shows the payee's
// categories from the server. The whole app against the invented server, fresh for each test; the payee search can be held.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

/** Payee searches wait for `release` while `held` is set; the categories read waits while `categoriesHeld` is set. */
let held: Promise<void> | null = null;
let categoriesHeld: Promise<void> | null = null;
let writes: { method: string; args: unknown[] }[] = [];
function holding(api: Api): Api {
  return new Proxy(api, {
    get(target, key: string) {
      const value = (target as unknown as Record<string, unknown>)[key];
      if (key !== 'forBudget' || typeof value !== 'function') return value;
      return (budgetId: string) => {
        const scoped = (value as (id: string) => BudgetApi).call(target, budgetId);
        return new Proxy(scoped, {
          get(t, k: string) {
            const fn = (t as unknown as Record<string, unknown>)[k];
            if (typeof fn !== 'function') return fn;
            const call = (args: unknown[]) => (fn as (...a: unknown[]) => Promise<unknown>).apply(t, args);
            if (k === 'searchPayees') return async (...args: unknown[]) => { const answer = await call(args); if (held) await held; return answer; };
            if (k === 'listCategories') return async (...args: unknown[]) => { const answer = await call(args); if (categoriesHeld) await categoriesHeld; return answer; };
            if (k === 'updateTransaction') return (...args: unknown[]) => { writes.push({ method: k, args }); return call(args); };
            return fn;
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

const RAW = 'INVENTED MART 5434 NOWHERE';
const GROCER = 'Harvest Lane Grocer';
const fed = (date: string, amountCents: number, payeeName = RAW) => ({ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date, amountCents, payeeName });
let plain: Api;
const serve = (rows: ReturnType<typeof fed>[]) => { plain = createFixtureApi({ signedIn: true, fedRows: rows }); server.api = holding(plain); };
beforeEach(() => { sessionStorage.clear(); held = null; categoriesHeld = null; writes = []; });
afterEach(() => { cleanup(); localStorage.clear(); });

const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const listOf = (box: HTMLElement) => {
  if (box.getAttribute('aria-expanded') !== 'true') fireEvent.focus(box);
  const list = document.getElementById(box.getAttribute('aria-controls') ?? '');
  return [...(list?.querySelectorAll('.phead, [role="option"]') ?? [])].map((el) =>
    el.classList.contains('phead') ? `# ${el.textContent}` : (el.getAttribute('data-label') ?? ''));
};
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLElement;
const clickTwice = async (name: RegExp) => { const row = await rowOf(name); fireEvent.click(row); fireEvent.click(row); };
const valueOf = (el: HTMLElement) => (el as HTMLInputElement).value;

describe('The edit row on a waiting bank row and the payee’s category', () => {
  it('opens a row that arrived on a known payee with the payee’s category, and Suggested lists its categories', async () => {
    serve([fed('2026-12-08', -1234, GROCER)]);
    open();
    await clickTwice(/^Select Harvest Lane Grocer, −\$12\.34/);

    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(valueOf(category)).toBe('Living: Groceries'));
    await waitFor(() => expect(listOf(category).slice(0, 3)).toEqual(['# Suggested', 'Living: Groceries', 'Living: Household']));
  });

  it('fills the top suggestion when the payee’s name is typed whole, even if the search answers after the text', async () => {
    serve([fed('2026-12-08', -1234)]);
    open();
    await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    let release: () => void = () => undefined;
    held = new Promise<void>((r) => { release = r; });
    try {
      type(payee, GROCER);
      expect(valueOf(category)).toBe('');
    } finally { release(); }

    await waitFor(() => expect(valueOf(category)).toBe('Living: Groceries'));
    expect(listOf(category).slice(0, 3)).toEqual(['# Suggested', 'Living: Groceries', 'Living: Household']);
  });

  it('fills nothing on a plain loan row, which takes no category, whatever the payee was used with', async () => {
    serve([{ ...fed('2026-12-08', -1234), accountId: 'mortgage' }]);
    open('mortgage');
    await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    const box = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(listOf(box)).toContain('Living: Groceries'));
    type(payee, GROCER);
    // The search has answered with the payee's categories, still offered as suggestions.
    await waitFor(() => expect(listOf(box)[0]).toBe('# Suggested'));
    expect(valueOf(box)).toBe('');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    await rowOf(/^Select Harvest Lane Grocer, −\$12\.34/);
    const stored = (await plain.forBudget(FIXTURE_BUDGET_ID).getRegister('mortgage', {})).transactions.find((t) => t.amountCents === -1234);
    expect(stored).toMatchObject({ payeeName: GROCER, categoryId: null, isIncome: false, state: 'cleared' });
  });

  it('shows the payee’s category on the other waiting rows the rule moved', async () => {
    serve([fed('2026-12-07', -2000), fed('2026-12-08', -1234)]);
    open();
    await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    type(payee, GROCER);
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(valueOf(category)).toBe('Living: Groceries'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    const moved = await rowOf(/^Select Harvest Lane Grocer, −\$20\.00/);
    await waitFor(() => expect(moved.querySelector('td[title="Living: Groceries"]')).toBeTruthy());
  });

  it('never fills over a stored row’s own category when the categories answer after the payee search', async () => {
    serve([]);
    let release: () => void = () => undefined;
    categoriesHeld = new Promise<void>((r) => { release = r; });
    try {
      open();
      await clickTwice(/^Select Saltbush Kitchen, −\$142\.00/);
      const payee = await screen.findByRole('combobox', { name: /^Payee, / });
      type(payee, GROCER);
      // The search answers with the payee and its suggestions before the categories do.
      await waitFor(() => expect(listOf(payee)).toContain(GROCER));
    } finally { release(); }

    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(valueOf(category)).toBe('Living: Eating out'));
    // Nothing later fills over it.
    await waitFor(() => expect(listOf(category).slice(0, 3)).toEqual(['# Suggested', 'Living: Groceries', 'Living: Household']));
    expect(valueOf(category)).toBe('Living: Eating out');
  });

  it('never lets a late search answer replace the category Save sent', async () => {
    serve([fed('2026-12-08', -1234)]);
    open();
    await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    const category = await screen.findByRole('combobox', { name: /^Category, / });
    await waitFor(() => expect(listOf(category)).toContain('Living: Fuel'));
    let release: () => void = () => undefined;
    held = new Promise<void>((r) => { release = r; });
    try {
      type(payee, GROCER);
      type(category, 'Living: Fuel');
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(writes).toHaveLength(1));
    } finally { release(); }

    expect(writes[0]?.args[1]).toMatchObject({ payeeName: GROCER, categoryId: 'fuel' });
    const moved = await rowOf(/^Select Harvest Lane Grocer, −\$12\.34/);
    await waitFor(() => expect(moved.querySelector('td[title="Living: Fuel"]')).toBeTruthy());
  });
});
