import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';

// The Category list's Suggested section and Available figures (owner, 1 December 2026; mockups/register.html), both from
// the server: Suggested is every category used with the chosen payee (the payee search's `usedCategories`), and each
// category shows what is Available in it this month (the budget month read). The client works out neither.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

/** The budget month read waits for `release` while `held` is set, so a test can see the list before it arrives. */
let held: Promise<void> | null = null;
let budgetReads = 0;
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
            if (k !== 'getBudget' || typeof fn !== 'function') return fn;
            return async (...args: unknown[]) => { budgetReads++; if (held) await held; return (fn as (...a: unknown[]) => unknown).apply(t, args); };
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

let plain: Api;
beforeEach(() => { sessionStorage.clear(); held = null; budgetReads = 0; plain = createFixtureApi({ signedIn: true }); server.api = holding(plain); });
afterEach(() => { cleanup(); localStorage.clear(); });

const addRow = async () => {
  await waitFor(() => expect(document.querySelector('td[title="Living: Fuel"]')).toBeTruthy());
  fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
};
const listOf = (box: HTMLElement) => {
  const list = document.getElementById(box.getAttribute('aria-controls') ?? '');
  if (!list) throw new Error('no list open');
  return list;
};
const shown = (box: HTMLElement) => [...listOf(box).querySelectorAll('.phead, [role="option"]')].map((el) =>
  el.classList.contains('phead') ? `# ${el.textContent}` : (el.querySelector('span')?.textContent ?? ''));
const figureOf = (box: HTMLElement, name: string) => within(listOf(box)).getAllByRole('option', { name: new RegExp(`^${name}`) })[0]?.querySelector('.pav');
const choosePayee = async (name: string) => {
  const payee = await screen.findByRole('combobox', { name: /^Payee, new transaction/ });
  fireEvent.change(payee, { target: { value: name } });
  const option = await within(listOf(payee)).findByRole('option', { name });
  fireEvent.click(option);
};

describe('the Category list\'s Suggested section', () => {
  it('lists every category used with the payee, most used first, from the payee search', async () => {
    const found = await plain.forBudget(FIXTURE_BUDGET_ID).searchPayees('Harvest Lane Grocer');
    // Groceries on a row and on a split line, Household on a split line.
    expect(found[0]?.usedCategories).toEqual([{ categoryId: 'groceries', count: 2 }, { categoryId: 'household', count: 1 }]);
    open();
    await addRow();
    await choosePayee('Harvest Lane Grocer');
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.focus(category);
    const items = shown(category);
    expect(items.slice(0, 5)).toEqual(['# Suggested', 'Living: Groceries', 'Living: Household', '# Income', 'Unallocated']);
  });

  it('fills the box with the most used category by default', async () => {
    open();
    await addRow();
    await choosePayee('Harvest Lane Grocer');
    expect((screen.getByRole('combobox', { name: /^Category, new transaction/ }) as HTMLInputElement).value).toBe('Living: Groceries');
  });

  it('fills the box with the last used category for a payee set to it, in the order the server gives', async () => {
    const b = plain.forBudget(FIXTURE_BUDGET_ID);
    const grocer = (await b.searchPayees('Harvest Lane Grocer'))[0];
    await b.updatePayee(grocer?.id ?? '', { categoryChoice: 'lastUsed' });
    const order = (await b.searchPayees('Harvest Lane Grocer'))[0]?.usedCategories.map((u) => u.categoryId) ?? [];
    open();
    await addRow();
    await choosePayee('Harvest Lane Grocer');
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    expect((category as HTMLInputElement).value).toBe(order[0] === 'household' ? 'Living: Household' : 'Living: Groceries');
  });

  it('fills nothing for a payee with no history', async () => {
    open();
    await addRow();
    await choosePayee('Driftwood Picture Framers');
    expect((screen.getByRole('combobox', { name: /^Category, new transaction/ }) as HTMLInputElement).value).toBe('');
  });

  it('leaves a hidden category out', async () => {
    await plain.forBudget(FIXTURE_BUDGET_ID).updateCategory('household', { isHidden: true });
    open();
    await addRow();
    await choosePayee('Harvest Lane Grocer');
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.focus(category);
    expect(shown(category).slice(0, 3)).toEqual(['# Suggested', 'Living: Groceries', '# Income']);
  });

  it('is not offered on a transfer or on a split line', async () => {
    open();
    await addRow();
    await choosePayee('Harvest Lane Grocer');
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.change(category, { target: { value: 'Split' } });
    const line = await screen.findByRole('combobox', { name: 'Category, line 2' });
    fireEvent.focus(line);
    expect(shown(line)).not.toContain('# Suggested');
  });
});

describe('Available beside each category', () => {
  it('shows this month\'s figure from the budget, Unallocated\'s beside Unallocated, in the budget page\'s colours', async () => {
    open();
    await addRow();
    const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
    fireEvent.focus(category);
    await waitFor(() => expect(figureOf(category, 'Groceries')?.textContent).toBe('$1,167.20'));
    expect(figureOf(category, 'Groceries')?.className).toBe('pav');
    expect(figureOf(category, 'Unallocated')?.textContent).toBe('$342.00');
    expect(figureOf(category, 'Eating out')?.className).toBe('pav neg');
    expect(figureOf(category, 'Phones')?.className).toBe('pav zero');
    // Split has no figure.
    expect(figureOf(category, 'Split')).toBeNull();
  });

  it('shows no figures, not zeros, until the budget has arrived', async () => {
    let release: () => void = () => undefined;
    held = new Promise<void>((r) => { release = r; });
    try {
      open();
      await addRow();
      const category = await screen.findByRole('combobox', { name: /^Category, new transaction/ });
      fireEvent.focus(category);
      await waitFor(() => expect(budgetReads).toBeGreaterThan(0));
      expect(shown(category)).toContain('Groceries');
      expect(listOf(category).querySelectorAll('.pav')).toHaveLength(0);
    } finally { release(); }
    const category = screen.getByRole('combobox', { name: /^Category, new transaction/ });
    await waitFor(() => expect(figureOf(category, 'Groceries')?.textContent).toBe('$1,167.20'));
  });

  it('is read only while a row is open', async () => {
    open();
    await waitFor(() => expect(document.querySelector('td[title="Living: Fuel"]')).toBeTruthy());
    expect(budgetReads).toBe(0);
    fireEvent.click(await screen.findByRole('button', { name: /Add transaction/ }));
    await waitFor(() => expect(budgetReads).toBe(1));
  });
});
