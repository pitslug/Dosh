import { afterEach, describe, expect, it } from 'vitest';
import type { Budget } from '../api/types';
import {
  accountPath, allAccountsPath, loanSimulatorPath, reportsPath, budgetGroupsKey, budgetIdOf, budgetPath, budgetSettingsPath, budgetToOpen, budgetViewKey, forgetBudget, LAST_BUDGET_KEY, lastBudget, registerViewKey, rememberBudget, switchPath,
} from './paths';

const budget = (id: string, name: string): Budget => ({ id, name, weekCountWeekday: 'friday', createdAt: '2026-01-01T00:00:00Z', canEdit: true });
const list = [budget('a', 'Alpha'), budget('b', 'Beta')];

afterEach(() => localStorage.clear());

describe('budget addresses', () => {
  it('puts every budget page under /b/{budgetId}', () => {
    expect(budgetPath('b 1')).toBe('/b/b%201/budget');
    expect(budgetPath('b1', 'accounts')).toBe('/b/b1/accounts');
    expect(accountPath('b1', 'acc 1')).toBe('/b/b1/accounts/acc%201');
    expect(budgetIdOf('/b/b%201/accounts/x')).toBe('b 1');
    expect(budgetIdOf('/settings')).toBeNull();
    expect(budgetIdOf('/budget')).toBeNull();
  });

  it('switches to the same page of the other budget, and to its Budget page from an account or from Settings', () => {
    expect(switchPath('/b/a/budget', '?month=2027-01', 'b')).toBe('/b/b/budget?month=2027-01');
    expect(switchPath('/b/a/accounts', '', 'b')).toBe('/b/b/accounts');
    // An account belongs to the old budget, so the other budget's Budget page, not an account id from elsewhere.
    expect(switchPath('/b/a/accounts/acc1', '?todo=1', 'b')).toBe('/b/b/budget');
    expect(switchPath('/settings', '?section=people', 'b')).toBe('/b/b/budget');
  });

  it('puts All accounts at /b/{budgetId}/accounts/all, and switches to the other budget’s, leaving the filters behind', () => {
    expect(allAccountsPath('b 1')).toBe('/b/b%201/accounts/all');
    expect(switchPath('/b/a/accounts/all', '?accountId=x', 'b')).toBe('/b/b/accounts/all');
  });

  it('puts the loan simulator at /b/{budgetId}/loan-simulator, started from a loan by its id, and switches to the other budget’s', () => {
    expect(loanSimulatorPath('b 1')).toBe('/b/b%201/loan-simulator');
    expect(loanSimulatorPath('b1', 'acc 1')).toBe('/b/b1/loan-simulator?loan=acc%201');
    expect(switchPath('/b/a/loan-simulator', '?loan=x', 'b')).toBe('/b/b/loan-simulator');
  });

  it('puts the reports at /b/{budgetId}/reports/{tab}, and switches to the other budget’s tab, leaving the filters behind', () => {
    expect(reportsPath('b 1', 'net-worth')).toBe('/b/b%201/reports/net-worth');
    expect(reportsPath('b1', 'spending', '?range=all')).toBe('/b/b1/reports/spending?range=all');
    expect(switchPath('/b/a/reports/spending', '?accounts=x&focus=y', 'b')).toBe('/b/b/reports/spending');
    expect(switchPath('/b/a/reports', '', 'b')).toBe('/b/b/reports/net-worth');
    expect(switchPath('/b/a/reports/nonsense', '', 'b')).toBe('/b/b/reports/net-worth');
  });

  it('puts a budget’s own settings at /b/{budgetId}/settings, and switches between budgets’ settings', () => {
    expect(budgetSettingsPath('b 1')).toBe('/b/b%201/settings');
    expect(switchPath('/b/a/settings', '', 'b')).toBe('/b/b/settings');
  });
});

describe('which budget / opens', () => {
  it('is the last-opened budget while the list still has it, otherwise the first by name', () => {
    expect(budgetToOpen(list, 'b')?.id).toBe('b');
    expect(budgetToOpen(list, 'gone')?.id).toBe('a');
    expect(budgetToOpen(list, null)?.id).toBe('a');
    expect(budgetToOpen([], 'a')).toBeNull();
  });

  it('keeps the last-opened budget under last-budget, and forgets only that budget', () => {
    rememberBudget('b');
    expect(localStorage.getItem(LAST_BUDGET_KEY)).toBe('b');
    expect(lastBudget()).toBe('b');
    forgetBudget('a');
    expect(lastBudget()).toBe('b');
    forgetBudget('b');
    expect(lastBudget()).toBeNull();
  });
});

describe('storage keys', () => {
  it('give each budget its own budget view and register view', () => {
    expect(budgetViewKey('b1')).toBe('budget-view:b1');
    expect(budgetViewKey('b1')).not.toBe(budgetViewKey('b2'));
    expect(registerViewKey('b1', 'acc')).toBe('register-view:b1:acc');
    expect(registerViewKey('b1', 'acc')).not.toBe(registerViewKey('b2', 'acc'));
  });

  it('give each budget its own collapsed groups', () => {
    expect(budgetGroupsKey('b1')).toBe('budget-groups:b1');
    expect(budgetGroupsKey('b1')).not.toBe(budgetGroupsKey('b2'));
  });
});
