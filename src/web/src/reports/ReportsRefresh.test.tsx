import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../api/api';
import type { ReportFilters, ReportTab, ValuationHistory } from '../api/types';

// A write refreshes the reports (docs/SPEC.md 4.28): every write that can change a report's figures or names has the reports
// in its stale list, so a report read before the write is read again, under the production stale time (30 s, no refetch on
// focus), whether its page is on screen or comes back to a key still fresh in the cache.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { App } = await import('../App');
const { keys, useInvalidateMerge, useInvalidateMoney, useInvalidatePayees, useInvalidatePlan } = await import('../queries');

const B = FIXTURE_BUDGET_ID;

/** The production query defaults (`main.tsx`), retries aside. */
const production = () => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000, refetchOnWindowFocus: false } } });

/** Every report read sent to the invented server. */
function watchReports() {
  const sent: { tab: ReportTab }[] = [];
  const api = createFixtureApi({ signedIn: true, viewer: 'admin' });
  const forBudget = api.forBudget.bind(api);
  server.api = {
    ...api,
    forBudget: (id: string): BudgetApi => {
      const b = forBudget(id);
      return new Proxy(b, {
        get: (t, k) => k !== 'getReport' ? (t as unknown as Record<string | symbol, unknown>)[k]
          : (tab: ReportTab, filters: ReportFilters) => { sent.push({ tab }); return b.getReport(tab, filters); },
      });
    },
  };
  return sent;
}

function Back() {
  const navigate = useNavigate();
  return <button type="button" onClick={() => navigate(-1)}>Back (test)</button>;
}

function open(url: string) {
  const qc = production();
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Back /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const settled = (qc: QueryClient) => waitFor(() => { if (qc.isFetching()) throw new Error('still reading'); });

beforeEach(() => { sessionStorage.clear(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the reports key', () => {
  it('is under one prefix for every tab and filter, inside the budget', () => {
    expect(keys.reportsAll('b1')).toEqual(['b', 'b1', 'reports']);
    expect(keys.report('b1', 'spending', {} as ReportFilters).slice(0, 3)).toEqual(keys.reportsAll('b1'));
  });
});

describe('a refresh after a write reads a report again, under the production stale time', () => {
  const refreshes = {
    'a money write (useInvalidateMoney)': useInvalidateMoney,
    'a categories merge (useInvalidateMerge)': useInvalidateMerge,
    'a category rename or move (useInvalidatePlan)': useInvalidatePlan,
    'a payee rename or merge (useInvalidatePayees)': useInvalidatePayees,
  } as const;

  for (const [name, useRefresh] of Object.entries(refreshes)) {
    it(`after ${name}, a report left fresh in the cache is read again when its page comes back`, async () => {
      const qc = production();
      const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
      let reads = 0;
      const useReport = () => useQuery({ queryKey: keys.report('home', 'profit-loss', {} as ReportFilters), queryFn: () => ++reads });
      const page = renderHook(() => useReport(), { wrapper });
      await waitFor(() => expect(page.result.current.data).toBe(1));
      page.unmount();

      const refresh = renderHook(() => useRefresh(), { wrapper });
      await act(async () => { await refresh.result.current('home'); });

      const back = renderHook(() => useReport(), { wrapper });
      await waitFor(() => expect(back.result.current.data).toBe(2));
      expect(reads).toBe(2);
    });
  }

  it('after an account dialog save, the report on screen is read again', async () => {
    const sent = watchReports();
    const qc = open(`/b/${B}/reports/profit-loss`);
    await waitFor(() => expect(sent).toHaveLength(1));
    await settled(qc);

    const link = await screen.findByRole('link', { name: 'Everyday' });
    link.focus();
    fireEvent.contextMenu(link);
    const name = await screen.findByLabelText('Name');
    fireEvent.change(name, { target: { value: 'Everyday spending' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(sent).toHaveLength(2));
    await screen.findByRole('link', { name: 'Everyday spending' });
  });

  it('after a valuation is added, Net worth left fresh in the cache is read again when its page comes back', async () => {
    const sent = watchReports();
    const qc = open(`/b/${B}/reports/net-worth`);
    await waitFor(() => expect(sent).toHaveLength(1));
    await settled(qc);

    fireEvent.click(await screen.findByRole('link', { name: 'Super, Alex' }));
    fireEvent.click(await screen.findByRole('button', { name: '+ Add valuation' }));
    fireEvent.change(await screen.findByLabelText('Value'), { target: { value: '90000' } });
    fireEvent.change(screen.getByLabelText('Date'), { target: { value: '2026-12-01' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(qc.getQueryData<ValuationHistory>(keys.valuations(B, 'super-a'))?.valuations.some((v) => v.amountCents === 9_000_000)).toBe(true));
    await settled(qc);
    expect(sent).toHaveLength(1);

    fireEvent.click(screen.getByRole('button', { name: 'Back (test)' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.tab).toBe('net-worth');
  });

  it('after a valuation is edited, and after one is deleted, Net worth is read again when its page comes back', async () => {
    const sent = watchReports();
    const qc = open(`/b/${B}/reports/net-worth`);
    await waitFor(() => expect(sent).toHaveLength(1));
    await settled(qc);

    fireEvent.click(await screen.findByRole('link', { name: 'Super, Alex' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit the valuation of 30 Nov 2026' }));
    fireEvent.change(await screen.findByLabelText('Value'), { target: { value: '85000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(qc.getQueryData<ValuationHistory>(keys.valuations(B, 'super-a'))?.valueCents).toBe(8_500_000));
    await settled(qc);
    fireEvent.click(screen.getByRole('button', { name: 'Back (test)' }));
    await waitFor(() => expect(sent).toHaveLength(2));

    fireEvent.click(await screen.findByRole('link', { name: 'Super, Alex' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Delete the valuation of 30 Nov 2026' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(qc.getQueryData<ValuationHistory>(keys.valuations(B, 'super-a'))?.valueCents).toBe(8_200_197));
    await settled(qc);
    expect(sent).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: 'Back (test)' }));
    await waitFor(() => expect(sent).toHaveLength(3));
    expect(sent[2]?.tab).toBe('net-worth');
  });
});
