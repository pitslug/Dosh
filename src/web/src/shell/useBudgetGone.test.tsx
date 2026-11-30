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

function setup(path: string) {
  const qc = new QueryClient();
  qc.setQueryData(keys.accounts('gone'), []);
  qc.setQueryData(keys.accounts('kept'), []);
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={qc}><MemoryRouter initialEntries={[path]}>{children}</MemoryRouter></QueryClientProvider>
  );
  renderHook(() => useBudgetGone(), { wrapper });
  return qc;
}

afterEach(() => { cleanup(); navigate.mockReset(); toast.mockReset(); localStorage.clear(); });

describe('useBudgetGone', () => {
  it('handles several refusals for one budget once: one move to /, one message', async () => {
    const qc = setup('/b/gone/budget');
    act(() => { reportBudgetGone('gone'); reportBudgetGone('gone'); reportBudgetGone('gone'); });
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenCalledWith('/', { replace: true });
    expect(toast).toHaveBeenCalledTimes(1);
    await vi.waitFor(() => expect(qc.getQueryData(keys.accounts('gone'))).toBeUndefined());
    expect(qc.getQueryData(keys.accounts('kept'))).toEqual([]);
  });

  it('stays on a page that is not the vanished budget’s, and says nothing', () => {
    setup('/b/kept/budget');
    act(() => reportBudgetGone('gone'));
    expect(navigate).not.toHaveBeenCalled();
    expect(toast).not.toHaveBeenCalled();
  });
});
