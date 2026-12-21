import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Account, LoanTerms, UpdateAccountRequest } from '../api/types';

// Loan details (which took a loan's terms over from the account window, SPEC 4.25) sends a loan's next repayment only when the owner edits it: the repayment need is the only holder
// of the schedule (SPEC 4.8). The accounts come from the server; the write is captured.
const served = vi.hoisted(() => ({ accounts: [] as Account[], sent: [] as UpdateAccountRequest[] }));
vi.mock('../queries', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../queries')>()),
  useAccounts: () => ({ data: served.accounts }),
}));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return {
    ...real,
    api: {
      ...real.api,
      forBudget: () => ({
        updateAccount: (_id: string, body: UpdateAccountRequest) => {
          served.sent.push(body);
          return Promise.resolve(served.accounts[0]);
        },
      }),
    },
  };
});

const { AccountDialog } = await import('./AccountDialog');
const { LoanDetails } = await import('../loan/LoanDetails');
const { BudgetScope } = await import('../budgets/scope');

const loanAccount = (loan: LoanTerms): Account => ({
  id: 'loan1', budgetId: 'b1', name: 'Home loan', group: 'loan', trackingKind: null, balanceCents: -100000, clearedBalanceCents: -100000, toApproveCents: 0, notClearedCents: 0,
  isClosed: false, hasTransactions: true, attentionCount: 0, paymentCategoryId: 'cat1', lastReconciledAt: null, loan, bankFeed: null, bankFeedStopped: false,
  owingTodayCents: 100000,
});
const terms = (nextDue: string | null): LoanTerms =>
  ({ rateBasisPoints: 550, repaymentCents: 320000, frequency: 'monthly', nextDue, offsetAccountId: null });

function open(account: Account) {
  served.accounts = [account];
  served.sent = [];
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
  qc.setQueryData(['budgets'], [{ id: 'b1', name: 'Home', weekCountWeekday: 'friday', createdAt: '2026-01-01T00:00:00Z', canEdit: true }]);
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter>
        <BudgetScope.Provider value="b1">
          <LoanDetails account={account} onClose={() => {}} />
        </BudgetScope.Provider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const box = (label: string) => screen.getByLabelText(label) as HTMLInputElement;

afterEach(cleanup);

describe('Loan details’ next repayment', () => {
  it('is left out of a save that did not touch it', async () => {
    open(loanAccount(terms('2026-12-21')));
    fireEvent.change(box('Repayment'), { target: { value: '3300.00' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(served.sent).toHaveLength(1));
    expect(served.sent[0]?.loan).toEqual({ repaymentCents: 330000, frequency: 'monthly', offsetAccountId: null });
  });

  it('is sent when the owner moves it', async () => {
    open(loanAccount(terms('2026-12-21')));
    fireEvent.change(box('Next repayment'), { target: { value: '2026-12-28' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(served.sent).toHaveLength(1));
    expect(served.sent[0]?.loan).toMatchObject({ nextDue: '2026-12-28' });
  });

  it('saves a loan reporting no next repayment without asking for one, and takes one the owner types', async () => {
    open(loanAccount(terms(null)));
    expect(box('Next repayment').readOnly).toBe(false);
    fireEvent.change(box('Repayment'), { target: { value: '3300.00' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(served.sent).toHaveLength(1));
    expect(served.sent[0]?.loan).not.toHaveProperty('nextDue');
    cleanup();

    open(loanAccount(terms(null)));
    fireEvent.change(box('Next repayment'), { target: { value: '2027-01-05' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(served.sent).toHaveLength(1));
    expect(served.sent[0]?.loan).toMatchObject({ nextDue: '2027-01-05' });
  });
});

describe('the account window\'s return of the focus', () => {
  const closeFrom = (target: { mode: 'edit'; id: string } | { mode: 'add'; budgetId: string }) => {
    served.accounts = [loanAccount(terms(null))];
    const opener = document.createElement('a');
    opener.href = '#';
    document.body.appendChild(opener);
    opener.focus();
    const calls: unknown[][] = [];
    const spy = vi.spyOn(HTMLElement.prototype, 'focus').mockImplementation(function (this: HTMLElement, ...args: unknown[]) { if (this === opener) calls.push(args); });
    try {
      const view = render(
        <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } })}>
          <MemoryRouter><BudgetScope.Provider value="b1"><AccountDialog target={target} onClose={() => {}} /></BudgetScope.Provider></MemoryRouter>
        </QueryClientProvider>,
      );
      view.unmount();
    } finally { spy.mockRestore(); opener.remove(); }
    return calls;
  };

  it('goes back to the account link quietly, so a keyboard close leaves no pencil standing in for the dot', () => {
    expect(closeFrom({ mode: 'edit', id: 'loan1' })).toEqual([[{ focusVisible: false }]]);
  });

  it('goes back to the Add account button as any dialog does', () => {
    expect(closeFrom({ mode: 'add', budgetId: 'b1' })).toEqual([[]]);
  });
});

describe('the account window\'s balance words', () => {
  const cash = (balanceCents: number): Account => ({ ...loanAccount(terms(null)), id: 'cash1', name: 'Everyday', group: 'cash', balanceCents, loan: null });
  const openDialog = (account: Account) => {
    served.accounts = [account];
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } })}>
        <MemoryRouter><BudgetScope.Provider value="b1"><AccountDialog target={{ mode: 'edit', id: account.id }} onClose={() => {}} /></BudgetScope.Provider></MemoryRouter>
      </QueryClientProvider>,
    );
  };

  it('shows the balance and keeps why it is not edited behind an i', () => {
    openDialog(cash(12345));
    expect(screen.getByText(/^Balance \$123\.45\./)).toBeTruthy();
    expect(screen.getByText(/If it is wrong, reconcile the account\.$/)).toBeTruthy();
    const tip = screen.getByRole('button', { name: 'About the balance' });
    const words = document.getElementById(tip.getAttribute('aria-controls') ?? '');
    expect(words?.hidden).toBe(true);
    expect(words?.textContent).toBe("It comes from the account's transactions, so it is not edited here.");
  });

  it('says once that closing needs a zero balance, with no tooltip on the button', () => {
    openDialog(cash(12345));
    expect(screen.getByText('Close account needs a zero balance.')).toBeTruthy();
    const close = screen.getByRole('button', { name: 'Close account' }) as HTMLButtonElement;
    expect(close.disabled).toBe(true);
    expect(close.title).toBe('');
  });
});

describe('the account window\'s kind for a tracking account (SPEC 4.29)', () => {
  const tracking = (hasTransactions: boolean): Account => ({
    ...loanAccount(terms(null)), id: 'super1', name: 'Super, Sam', group: 'tracking', trackingKind: 'super', balanceCents: 1_250_000, loan: null,
    paymentCategoryId: null, hasTransactions, owingTodayCents: null,
  });
  const openDialog = (account: Account) => {
    served.accounts = [account];
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } })}>
        <MemoryRouter><BudgetScope.Provider value="b1"><AccountDialog target={{ mode: 'edit', id: account.id }} onClose={() => {}} /></BudgetScope.Provider></MemoryRouter>
      </QueryClientProvider>,
    );
  };

  it('offers the tracking kinds only and says why, so a save can change the tracking kind but never leave Tracking', () => {
    openDialog(tracking(false));
    const kind = screen.getByLabelText('Kind of account') as HTMLSelectElement;
    expect(kind.disabled).toBe(false);
    expect(Array.from(kind.options).map((o) => o.value)).toEqual(['property', 'super', 'investment', 'other']);
    expect(screen.getByText('A tracking account stays a tracking account. To make it another kind, close it and add a new account.')).toBeTruthy();
    expect(screen.queryByText('The kind cannot change once the account has transactions.')).toBeNull();
  });

  it('saves a new tracking kind and sends no change of group', async () => {
    served.sent = [];
    openDialog(tracking(false));
    fireEvent.change(screen.getByLabelText('Kind of account'), { target: { value: 'property' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(served.sent).toHaveLength(1));
    expect(served.sent[0]).toMatchObject({ trackingKind: 'property' });
    expect(served.sent[0]?.group).toBeUndefined();
  });

  it('still offers every kind on an account of another kind with no transactions', () => {
    openDialog({ ...tracking(false), group: 'cash', trackingKind: null, id: 'cash2', name: 'Spare' });
    const kind = screen.getByLabelText('Kind of account') as HTMLSelectElement;
    expect(kind.disabled).toBe(false);
    expect(Array.from(kind.options).map((o) => o.value)).toContain('super');
    expect(Array.from(kind.options).map((o) => o.value)).toContain('cash');
  });
});
