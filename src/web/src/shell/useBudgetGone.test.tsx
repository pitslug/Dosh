import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';

// What the hook does is counted directly: each navigation and each message.
const navigate = vi.hoisted(() => vi.fn());
const toast = vi.hoisted(() => vi.fn());
vi.mock('react-router-dom', async (importOriginal) => ({ ...(await importOriginal<typeof import('react-router-dom')>()), useNavigate: () => navigate }));
vi.mock('../ui/Toast', async (importOriginal) => ({ ...(await importOriginal<typeof import('../ui/Toast')>()), useToast: () => toast }));

const { reportBudgetGone } = await import('../api/budgetGone');
const { useBudgetGone } = await import('./useBudgetGone');
const { keys } = await import('../queries');
const { UndoProvider, useUndoHistory } = await import('./UndoProvider');
const { budgetUndoPage, registerUndoPage } = await import('../register/undo');
const hookSource = Object.values(import.meta.glob<string>('./useBudgetGone.ts', { query: '?raw', import: 'default', eager: true }))[0] ?? '';

function setup(path: string) {
  const qc = new QueryClient();
  qc.setQueryData(keys.accounts('gone'), []);
  qc.setQueryData(keys.accounts('kept'), []);
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={qc}><MemoryRouter initialEntries={[path]}><UndoProvider>{children}</UndoProvider></MemoryRouter></QueryClientProvider>
  );
  const hook = renderHook(() => { useBudgetGone(); return useUndoHistory(); }, { wrapper });
  return { qc, hook };
}

afterEach(() => { cleanup(); navigate.mockReset(); toast.mockReset(); localStorage.clear(); });

describe('useBudgetGone', () => {
  it('handles several refusals for one budget once: one move to /, one message', async () => {
    const { qc } = setup('/b/gone/budget');
    act(() => { reportBudgetGone('gone'); reportBudgetGone('gone'); reportBudgetGone('gone'); });
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenCalledWith('/', { replace: true });
    expect(toast).toHaveBeenCalledTimes(1);
    await vi.waitFor(() => expect(qc.getQueryData(keys.accounts('gone'))).toBeUndefined());
    expect(qc.getQueryData(keys.accounts('kept'))).toEqual([]);
  });

  it('handles a budget again once the budget list has it back: removed, given back and removed again on one page', () => {
    const { qc } = setup('/b/gone/budget');
    act(() => reportBudgetGone('gone'));
    expect(navigate).toHaveBeenCalledTimes(1);
    // A list without it changes nothing: a second refusal is still the same one.
    act(() => { qc.setQueryData(keys.budgets, [{ id: 'kept', name: 'Kept' }]); });
    act(() => reportBudgetGone('gone'));
    expect(navigate).toHaveBeenCalledTimes(1);
    // Given back: GET /budgets lists it again, so the next refusal is a new removal.
    act(() => { qc.setQueryData(keys.budgets, [{ id: 'kept', name: 'Kept' }, { id: 'gone', name: 'Gone' }]); });
    act(() => { reportBudgetGone('gone'); reportBudgetGone('gone'); });
    expect(navigate).toHaveBeenCalledTimes(2);
    expect(toast).toHaveBeenCalledTimes(2);
  });

  it('takes a vanished budget out of the cached budget list at once, so the list alone says whether it was given back', () => {
    const { qc } = setup('/b/gone/budget');
    act(() => { qc.setQueryData(keys.budgets, [{ id: 'kept', name: 'Kept' }, { id: 'gone', name: 'Gone' }]); });
    act(() => reportBudgetGone('gone'));
    expect(qc.getQueryData(keys.budgets)).toEqual([{ id: 'kept', name: 'Kept' }]);
    expect([navigate.mock.calls.length, toast.mock.calls.length]).toEqual([1, 1]);
    // Refused again on the same page while the list lacks it: the same refusal, so nothing moves and nothing is said.
    act(() => reportBudgetGone('gone'));
    expect([navigate.mock.calls.length, toast.mock.calls.length]).toEqual([1, 1]);
    expect(qc.getQueryData(keys.budgets)).toEqual([{ id: 'kept', name: 'Kept' }]);
  });

  it('keeps no record of budgets the list has again: it reads the list, never watches it', () => {
    expect(hookSource).toContain('keys.budgets');
    expect(hookSource).not.toMatch(/subscribe\(/);
  });

  it('stays on a page that is not the vanished budget’s, and says nothing', () => {
    setup('/b/kept/budget');
    act(() => reportBudgetGone('gone'));
    expect(navigate).not.toHaveBeenCalled();
    expect(toast).not.toHaveBeenCalled();
  });

  it('drops the vanished budget’s undo steps, on every page of it, and keeps the others', async () => {
    const { hook } = setup('/b/kept/budget');
    const pages = [budgetUndoPage('gone'), registerUndoPage('gone', 'everyday'), budgetUndoPage('kept')];
    for (const [i, page] of pages.entries()) {
      await act(() => hook.result.current.track(page, () => Promise.resolve({ id: `s${i}` }), (r) => ({ id: r.id, label: 'a step' })));
    }
    expect(pages.map((p) => hook.result.current.page(p).pair.undo.length)).toEqual([1, 1, 1]);
    act(() => reportBudgetGone('gone'));
    expect(pages.map((p) => hook.result.current.page(p).pair.undo.length)).toEqual([0, 0, 1]);
  });
});
