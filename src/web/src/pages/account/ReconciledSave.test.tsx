import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError } from '../../api';
import type { Api, BudgetApi } from '../../api/api';
import type { Register } from '../../api/types';

// A category change on a reconciled row never asks first; only saving a change to a locked field does (owner, 8 December
// 2026; SPEC 4.4). Edit opens the edit row at once; Save sends a category change alone and the row stays reconciled; a change
// the server's lock refuses (`reconciled_locked`) asks in the bar above the list, with the server's words: Unlock and save
// sends the same change with `unlock: true`, Cancel keeps the edit row open with what was typed. The quick category pick and
// the bulk change ask nothing because a row is reconciled. The whole app against the invented server; writes are recorded.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

let writes: { method: string; args: unknown[] }[] = [];
let shape: (list: Register) => Register = (l) => l;
/** While set, the next updateTransaction is refused with this error instead of reaching the invented server. */
let refuseNextUpdate: ApiError | null = null;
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
            if (typeof fn !== 'function') return fn;
            if (k === 'getRegister') return async (...args: unknown[]) => shape(await (fn as (...a: unknown[]) => Promise<Register>).apply(t, args));
            if (k !== 'updateTransaction' && k !== 'bulkTransactions' && k !== 'deleteTransaction') return fn;
            return (...args: unknown[]) => {
              if (k === 'updateTransaction' && refuseNextUpdate) { const e = refuseNextUpdate; refuseNextUpdate = null; return Promise.reject(e); }
              writes.push({ method: k, args });
              return (fn as (...a: unknown[]) => unknown).apply(t, args);
            };
          },
        });
      };
    },
  });
}

let qc: QueryClient;
function open(account = 'everyday') {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/${account}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); writes = []; shape = (l) => l; refuseNextUpdate = null; server.api = recording(createFixtureApi({ signedIn: true })); });
afterEach(() => { cleanup(); localStorage.clear(); });

const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLTableRowElement;
const grocer = () => rowOf(/^Select Harvest Lane Grocer, −\$184\.20/);
const clickTwice = (el: HTMLElement) => act(() => { fireEvent.click(el); fireEvent.click(el); });
const save = () => fireEvent.click(screen.getByRole('button', { name: 'Save' }));
const WORDS = 'Harvest Lane Grocer is reconciled. Saving changes its amount, so it will be unlocked and go back to cleared, and the account will need reconciling again.';
/** The November rows are in a past month, so a category change asks "Move the allocations too?" beneath the row: No sends it alone. */
const onlyTheCategoryInRow = async () => fireEvent.click(within(await screen.findByRole('group', { name: 'Move past allocations too, so those months keep their figures?' })).getByRole('button', { name: 'No' }));
const onlyTheCategory = async () => fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Move past allocations too, so those months keep their figures?' })).getByRole('button', { name: 'No' }));

describe('Edit on a reconciled row', () => {
  it('opens the edit row at once on the box that was clicked, with no prompt', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    const box = await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ });
    expect(document.activeElement).toBe(box);
    expect(document.querySelector('tr.unlock')).toBeNull();
    expect(screen.getByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeTruthy();
    expect(screen.getByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ })).toBeTruthy();
  });

  it('saves a category change alone, with no unlock, and the row stays reconciled', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    save();
    await onlyTheCategoryInRow();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ categoryId: 'household', moveAllocations: false });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    await waitFor(async () => expect((await grocer()).cells[4]?.textContent).toBe('Living: Household'));
    expect((await grocer()).querySelector('.st.r')).toBeTruthy();
  });

  it('asks in the bar above the list, in the server’s words, when Save changes a locked field, and sends nothing', async () => {
    open();
    clickTwice((await grocer()).cells[6] as HTMLElement);
    fireEvent.change(await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }), { target: { value: '190.00' } });
    save();
    const q = await screen.findByRole('alertdialog', { name: 'Unlock and save?' });
    expect(q.textContent).toContain(WORDS);
    expect([...q.querySelectorAll('button')].map((b) => b.textContent)).toEqual(['Unlock and save', 'Cancel']);
    expect(document.activeElement?.textContent).toBe('Unlock and save');
    expect(writes).toHaveLength(0);
  });

  it('Cancel keeps the edit row open with what was typed', async () => {
    open();
    clickTwice((await grocer()).cells[6] as HTMLElement);
    const out = await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ });
    fireEvent.change(out, { target: { value: '190.00' } });
    save();
    fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Unlock and save?' })).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect((screen.getByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }) as HTMLInputElement).value).toBe('190.00');
    expect(writes).toHaveLength(0);
  });

  it('Unlock and save sends the change with unlock, and the row ends cleared with the new amount', async () => {
    open();
    clickTwice((await grocer()).cells[6] as HTMLElement);
    fireEvent.change(await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }), { target: { value: '190.00' } });
    save();
    fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Unlock and save?' })).getByRole('button', { name: 'Unlock and save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toMatchObject({ unlock: true, amountCents: -19000 });
    const row = await rowOf(/^Select Harvest Lane Grocer, −\$190\.00/);
    expect(row.querySelector('.st.r')).toBeNull();
    expect(screen.queryByRole('combobox', { name: /^Payee, Harvest Lane Grocer/ })).toBeNull();
  });
});

describe('Unlock and save in the bar above the list', () => {
  const raise = async () => {
    open();
    clickTwice((await grocer()).cells[6] as HTMLElement);
    fireEvent.change(await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }), { target: { value: '190.00' } });
    save();
    return screen.findByRole('alertdialog', { name: 'Unlock and save?' });
  };

  it('follows Delete’s key rule: a held Enter does nothing, Escape cancels and keeps the row open, Enter says yes once', async () => {
    await raise();
    (document.activeElement as HTMLElement | null)?.blur();
    expect(fireEvent.keyDown(document.body, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect((screen.getByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }) as HTMLInputElement).value).toBe('190.00');
    expect(writes).toHaveLength(0);
    save();
    await screen.findByRole('alertdialog', { name: 'Unlock and save?' });
    (document.activeElement as HTMLElement | null)?.blur();
    fireEvent.keyDown(document.body, { key: 'Enter' });
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toMatchObject({ unlock: true, amountCents: -19000 });
  });

  it('ignores the second click of a double click on Unlock and save, and Undo waits while it asks', async () => {
    const q = await raise();
    expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(within(q).getByRole('button', { name: 'Unlock and save' }), { detail: 2 });
    await act(async () => {});
    expect(writes).toHaveLength(0);
    expect(screen.getByRole('alertdialog', { name: 'Unlock and save?' })).toBeTruthy();
  });
});

describe('Unlock and save holds no old form (review, 8 December 2026)', () => {
  const raise = async (amount = '190.00') => {
    open();
    clickTwice((await grocer()).cells[6] as HTMLElement);
    fireEvent.change(await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }), { target: { value: amount } });
    save();
    return screen.findByRole('alertdialog', { name: 'Unlock and save?' });
  };
  const out = () => screen.getByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ }) as HTMLInputElement;

  it('drops the question when the row is edited, and the next yes sends what the form shows', async () => {
    await raise();
    fireEvent.change(out(), { target: { value: '195.00' } });
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    save();
    fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Unlock and save?' })).getByRole('button', { name: 'Unlock and save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toMatchObject({ unlock: true, amountCents: -19500 });
  });

  it('Enter again while it asks asks once more, and one yes sends one write of what the form shows', async () => {
    await raise();
    fireEvent.keyDown(out(), { key: 'Enter' });
    // The fresh Save takes the question away at once, so no yes can answer it while that Save is on its way, and asks again.
    expect(screen.queryByRole('alertdialog')).toBeNull();
    fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Unlock and save?' })).getByRole('button', { name: 'Unlock and save' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toMatchObject({ unlock: true, amountCents: -19000 });
    await act(async () => {});
    expect(writes).toHaveLength(1);
  });

  it('Escape in the row closes it and the question with it, so nothing is sent', async () => {
    await raise();
    fireEvent.keyDown(out(), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ })).toBeNull());
    expect(screen.queryByRole('alertdialog')).toBeNull();
    await act(async () => {});
    expect(writes).toHaveLength(0);
  });

  it('the row’s Cancel closes it and the question with it, so nothing is sent', async () => {
    await raise();
    const cancels = screen.getAllByRole('button', { name: 'Cancel' }).filter((b) => b.closest('tr.editing'));
    fireEvent.click(cancels[0] as HTMLElement);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    await act(async () => {});
    expect(writes).toHaveLength(0);
  });

  it('asks when the write itself is refused as locked, though its preview was not', async () => {
    open();
    clickTwice((await grocer()).cells[4] as HTMLElement);
    fireEvent.change(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ }), { target: { value: 'Living: Household' } });
    refuseNextUpdate = new ApiError(409, WORDS, null, 'reconciled_locked');
    save();
    await onlyTheCategoryInRow();
    const q = await screen.findByRole('alertdialog', { name: 'Unlock and save?' });
    expect(q.textContent).toContain(WORDS);
    fireEvent.click(within(q).getByRole('button', { name: 'Unlock and save' }));
    await onlyTheCategoryInRow();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toMatchObject({ unlock: true, categoryId: 'household' });
  });
});

describe('Delete and Mark not cleared on a reconciled row ask to unlock (owner, 8 December 2026)', () => {
  it('the tick asks “Unlock and mark not cleared?” in the server’s words, and yes unlocks and unclears it in one write', async () => {
    open();
    fireEvent.click(within(await grocer()).getByRole('button', { name: /^Reconciled\. Harvest Lane Grocer/ }));
    const q = await screen.findByRole('alertdialog', { name: 'Unlock and mark not cleared?' });
    expect(q.textContent).toContain('Harvest Lane Grocer is reconciled. Marking it not cleared unlocks it, and the account will need reconciling again.');
    expect(writes).toHaveLength(0);
    fireEvent.click(within(q).getByRole('button', { name: 'Unlock and mark not cleared' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]?.args[1]).toEqual({ unlock: true, state: 'uncleared' });
    await waitFor(async () => expect((await grocer()).querySelector('.st.r')).toBeNull());
  });

  it('Delete asks “Unlock and delete?” in the server’s words, Cancel sends nothing, and yes unlocks and deletes it in one write', async () => {
    open();
    fireEvent.contextMenu((await grocer()).cells[2] as HTMLElement);
    fireEvent.click(within(screen.getByRole('menu')).getByRole('menuitem', { name: /^Delete/ }));
    const q = await screen.findByRole('alertdialog', { name: 'Unlock and delete?' });
    expect(q.textContent).toContain('Harvest Lane Grocer is reconciled. Deleting it unlocks it, and the account will need reconciling again.');
    fireEvent.click(within(q).getByRole('button', { name: 'Cancel' }));
    await act(async () => {});
    expect(writes).toHaveLength(0);
    // The row is the current row since its menu opened: Delete asks the same.
    fireEvent.keyDown(window, { key: 'Delete' });
    fireEvent.click(within(await screen.findByRole('alertdialog', { name: 'Unlock and delete?' })).getByRole('button', { name: 'Unlock and delete' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'deleteTransaction', args: [expect.any(String), true] });
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ })).toBeNull());
  });
});

describe('a category change on reconciled rows asks nothing', () => {
  it('the quick category pick saves at once', async () => {
    shape = (l) => ({ ...l, transactions: l.transactions.map((t) => (t.amountCents === -18420 ? { ...t, needsCategory: true } : t)) });
    open();
    fireEvent.change(await within(await grocer()).findByRole('combobox', { name: 'Category for Harvest Lane Grocer' }), { target: { value: 'household' } });
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'updateTransaction', args: [expect.any(String), { categoryId: 'household' }] });
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('the change of category on ticked rows saves at once', async () => {
    open();
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Harvest Lane Grocer, −\$184\.20/ }));
    fireEvent.click(await screen.findByRole('checkbox', { name: /^Select Coastline Fuel/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Change category' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'New category for the selected transactions' }), { target: { value: 'household' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await onlyTheCategory();
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toMatchObject({ method: 'bulkTransactions', args: [{ action: 'setCategory', categoryId: 'household' }] });
  });
});
