import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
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
  it('hang This month under the month’s name, between the arrows, so the arrows stay where they are in any month', async () => {
    open('2026-11');
    const nav = (await screen.findByRole('region', { name: 'Month and view' })).querySelector('.mline') as HTMLElement;
    const back = await within(nav).findByRole('button', { name: 'This month' });
    expect(within(nav).getByRole('button', { name: 'Previous month' })).toBe(nav.firstElementChild);
    expect(within(nav).getByRole('button', { name: 'Next month' })).toBe(nav.lastElementChild);
    expect(back.closest('.mname')).toBe(nav.children[1]);
  });

  it('draw Fund as a line of the fact, like the other facts’ links, never a full button', async () => {
    open('2026-12');
    // Fund it and Fund to next pay alike.
    const funds = await within(await headline()).findAllByRole('button', { name: /^Fund / });
    expect(funds.map((f) => f.textContent)).toEqual(['Fund it', 'Fund until next pay']);
    for (const fund of funds) {
      expect(fund.classList.contains('linkbtn')).toBe(true);
      expect(fund.classList.contains('btn')).toBe(false);
    }
  });

  it('keep Fund it a button when nothing is unallocated, and ask before going below zero', async () => {
    const api = holder.api?.forBudget(FIXTURE_BUDGET_ID);
    if (!api) throw new Error('missing');
    // Far more than the budget holds, so Unallocated goes below zero.
    await api.setAllocation('2026-12', 'groceries', 5_000_000, 'month', 'now');
    open('2026-12');
    const facts = within(await headline());
    const fund = await facts.findByRole('button', { name: 'Fund it' });
    expect(facts.queryByText('Nothing unallocated to fund it from')).toBeNull();
    fireEvent.click(fund);
    const box = await screen.findByRole('dialog', { name: /^Fund / });
    // No From Unallocated; the categories with spare money (Groceries now among them), then All of it last.
    const options = within(box).getAllByRole('option').map((o) => o.textContent ?? '');
    expect(options.some((o) => o.startsWith('From Unallocated'))).toBe(false);
    expect(options[0]?.startsWith('From Living: Groceries: ')).toBe(true);
    expect(options[options.length - 1]).toBe('All of it: takes Unallocated below zero');
  });
});
