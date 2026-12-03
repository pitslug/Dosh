import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useParams } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { BudgetScope } from '../../budgets/scope';
import { ToastProvider } from '../../ui/Toast';
import { UndoProvider } from '../../shell/UndoProvider';

// A fixture server of this file's own (December 2026), since one test allocates on it.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { BudgetPage } = await import('./BudgetPage');

function InBudget() {
  const { budgetId = '' } = useParams();
  return <BudgetScope.Provider value={budgetId}><BudgetPage /></BudgetScope.Provider>;
}

function open(month: string) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=${month}`]}>
          <Routes><Route path="/b/:budgetId/budget" element={<InBudget />} /></Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
}

const headline = () => screen.findByRole('region', { name: 'Headline figures' });

afterEach(() => { cleanup(); localStorage.clear(); });

describe('the headline controls', () => {
  it('put This month before the arrows, so the arrows stay where they are in any month', async () => {
    open('2026-11');
    const nav = within(await headline()).getByRole('group', { name: 'Month' });
    const back = await within(nav).findByRole('button', { name: 'This month' });
    expect(nav.firstElementChild).toBe(back);
    expect(within(nav).getByRole('button', { name: 'Next month' })).toBe(nav.lastElementChild);
  });

  it('draw Fund as a line of the fact, like the other facts’ links, never a full button', async () => {
    open('2026-12');
    const fund = await within(await headline()).findByRole('button', { name: /^Fund / });
    expect(fund.classList.contains('linkbtn')).toBe(true);
    expect(fund.classList.contains('btn')).toBe(false);
  });

  it('say so in words, with no dead button, when nothing is unallocated', async () => {
    const api = holder.api?.forBudget(FIXTURE_BUDGET_ID);
    if (!api) throw new Error('missing');
    // Far more than the budget holds, so Unallocated goes below zero.
    await api.setAllocation('2026-12', 'groceries', 5_000_000, 'month', 'now');
    open('2026-12');
    const facts = within(await headline());
    expect(await facts.findByText('Nothing unallocated to fund it from')).toBeTruthy();
    expect(facts.queryByRole('button', { name: /^Fund / })).toBeNull();
  });
});
