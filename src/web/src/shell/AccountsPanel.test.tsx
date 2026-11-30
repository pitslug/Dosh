import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { Account } from '../api/types';

// The panel reads the server's accounts and nothing else: no register, no rows. The counts here match no rows at all,
// so a dot can only come from the server's attentionCount.
const served = vi.hoisted(() => ({ accounts: [] as Account[] }));
vi.mock('../queries', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../queries')>()),
  useAccounts: () => ({ data: served.accounts }),
}));

const { AccountsPanel } = await import('./AccountsPanel');
const { BudgetScope } = await import('../budgets/scope');

const account = (id: string, name: string, attentionCount: number, extra: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 1000, clearedBalanceCents: 1000, isClosed: false,
  hasTransactions: true, attentionCount, paymentCategoryId: null, lastReconciledAt: null, loan: null, ...extra,
});

function show(accounts: Account[]) {
  served.accounts = accounts;
  render(
    <MemoryRouter>
      <BudgetScope.Provider value="b1">
        <AccountsPanel activeId={undefined} onAdd={null} onEdit={() => {}} />
      </BudgetScope.Provider>
    </MemoryRouter>,
  );
}
// The link's accessible name starts with the account's name; a dot inside it adds its words after.
const link = (name: string) => screen.getByRole('link', { name: new RegExp(`^${name}`) });
const row = (name: string) => link(name).closest('.acct') as HTMLElement;
const heading = (label: string) => screen.getByRole('button', { name: new RegExp(label) });

afterEach(cleanup);

describe('the attention dot in the accounts panel', () => {
  it('shows beside an account the server says has transactions waiting, and not beside one with none', () => {
    show([account('a1', 'Everyday', 7), account('a2', 'Bills', 0)]);
    expect(within(row('Everyday')).getByRole('img', { name: '7 transactions to approve or categorise' })).toBeTruthy();
    expect(within(row('Bills')).queryByRole('img')).toBeNull();
  });

  it('says how many, in the singular for one, to screen readers and as a tooltip', () => {
    show([account('a1', 'Everyday', 1), account('a2', 'Savings', 2)]);
    const one = within(row('Everyday')).getByRole('img');
    expect(one.getAttribute('aria-label')).toBe('1 transaction to approve or categorise');
    expect(one.getAttribute('title')).toBe('1 transaction to approve or categorise');
    expect(within(row('Savings')).getByRole('img').getAttribute('title')).toBe('2 transactions to approve or categorise');
  });

  it('keeps one link per account that wraps the name and the dot, so the row is clickable across the same width', () => {
    show([account('a1', 'Everyday', 3), account('a2', 'Bills', 0)]);
    const everyday = link('Everyday');
    expect(everyday.getAttribute('href')).toBe('/b/b1/accounts/a1');
    expect(everyday.textContent).toBe('Everyday');
    const dot = within(row('Everyday')).getByRole('img');
    expect(dot.closest('a')).toBe(everyday);
    expect(within(row('Everyday')).getAllByRole('link')).toHaveLength(1);
    // The same structure with or without a dot: the name sits in the link, the link fills the row's flexible part.
    expect(everyday.firstElementChild?.textContent).toBe('Everyday');
    expect(link('Bills').firstElementChild?.textContent).toBe('Bills');
    expect(everyday.firstElementChild?.className).toBe(link('Bills').firstElementChild?.className);
  });

  it('shows on a collapsed group heading when an account in it has one, and not when open', () => {
    show([account('a1', 'Everyday', 2), account('c1', 'Visa', 0, { group: 'credit' })]);
    expect(within(heading('Cash')).queryByRole('img')).toBeNull();
    fireEvent.click(heading('Cash'));
    expect(within(heading('Cash')).getByRole('img', { name: 'Holds transactions to approve or categorise' })).toBeTruthy();
    fireEvent.click(heading('Credit cards'));
    expect(within(heading('Credit cards')).queryByRole('img')).toBeNull();
  });

  it('follows the same rule for closed accounts, whose group starts collapsed', () => {
    show([account('a1', 'Old savings', 1, { isClosed: true, balanceCents: 0 })]);
    expect(within(heading('Closed')).getByRole('img')).toBeTruthy();
    fireEvent.click(heading('Closed'));
    expect(within(row('Old savings')).getByRole('img', { name: '1 transaction to approve or categorise' })).toBeTruthy();
  });
});
