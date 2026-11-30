import { afterEach, describe, expect, it } from 'vitest';
import type { ReactNode } from 'react';
import { act, cleanup, renderHook } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Me } from '../api/types';
import { keys } from '../queries';
import { budgetUndoPage, registerUndoPage } from '../register/undo';
import { UndoProvider, useUndoHistory } from './UndoProvider';

afterEach(cleanup);

const me = (id: string) => ({ id, username: id, displayName: id, isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null }) as Me;

function setup() {
  const qc = new QueryClient();
  qc.setQueryData(keys.me, me('u1'));
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}><UndoProvider>{children}</UndoProvider></QueryClientProvider>;
  const { result } = renderHook(() => useUndoHistory(), { wrapper });
  return { qc, result };
}
/** A write whose answer the test gives when it chooses. */
function deferred<T>() {
  let resolve: (v: T) => void = () => undefined;
  const promise = new Promise<T>((r) => { resolve = r; });
  return { promise, resolve };
}
const step = (r: { id: string }) => ({ id: r.id, label: `step ${r.id}` });
const ids = (list: readonly { id: string }[]) => list.map((s) => s.id);
const home = budgetUndoPage('home');

describe('UndoProvider', () => {
  it('orders steps by when their writes were sent when the answers overlap', async () => {
    const { result } = setup();
    const first = deferred<{ id: string }>(), second = deferred<{ id: string }>();
    let a!: Promise<unknown>, b!: Promise<unknown>;
    act(() => { a = result.current.track(home, () => first.promise, step); b = result.current.track(home, () => second.promise, step); });
    expect(result.current.page(home).pending).toBe(2);
    await act(async () => { second.resolve({ id: 'second' }); await b; });
    await act(async () => { first.resolve({ id: 'first' }); await a; });
    expect(ids(result.current.page(home).pair.undo)).toEqual(['first', 'second']);
    expect(result.current.page(home).pending).toBe(0);
  });

  it('does not push a write in flight when everything is cleared', async () => {
    const { result } = setup();
    const w = deferred<{ id: string }>();
    let p!: Promise<unknown>;
    act(() => { p = result.current.track(home, () => w.promise, step); });
    act(() => result.current.clear());
    await act(async () => { w.resolve({ id: 'late' }); await p; });
    expect(result.current.page(home).pair.undo).toEqual([]);
    expect(result.current.page(home).pending).toBe(0);
  });

  it('does not push a write in flight on a budget that was dropped, but does on another budget', async () => {
    const { result } = setup();
    const other = budgetUndoPage('other');
    const gone = deferred<{ id: string }>(), kept = deferred<{ id: string }>();
    let p!: Promise<unknown>, q!: Promise<unknown>;
    act(() => { p = result.current.track(home, () => gone.promise, step); q = result.current.track(other, () => kept.promise, step); });
    act(() => result.current.dropBudget('home'));
    await act(async () => { gone.resolve({ id: 'g' }); kept.resolve({ id: 'k' }); await Promise.all([p, q]); });
    expect(result.current.page(home).pair.undo).toEqual([]);
    expect(ids(result.current.page(other).pair.undo)).toEqual(['k']);
  });

  it('forgets everything when the query cache is cleared, as every sign-out does', async () => {
    const { qc, result } = setup();
    const page = registerUndoPage('home', 'everyday');
    await act(() => result.current.track(page, () => Promise.resolve({ id: 's' }), step));
    expect(result.current.page(page).pair.undo).toHaveLength(1);
    act(() => qc.clear());
    expect(result.current.page(page).pair.undo).toEqual([]);
  });

  it('forgets everything when a different person is signed in', async () => {
    const { qc, result } = setup();
    await act(() => result.current.track(home, () => Promise.resolve({ id: 's' }), step));
    act(() => qc.setQueryData(keys.me, me('u1')));
    expect(result.current.page(home).pair.undo).toHaveLength(1);
    act(() => qc.setQueryData(keys.me, me('u2')));
    expect(result.current.page(home).pair.undo).toEqual([]);
  });

  it('leaves redo empty when a write answered while an undo was running', async () => {
    const { result } = setup();
    await act(() => result.current.track(home, () => Promise.resolve({ id: 'a' }), step));
    act(() => { result.current.begin(home); });
    // A write answers while the undo of `a` is out.
    await act(() => result.current.track(home, () => Promise.resolve({ id: 'b' }), step));
    act(() => { result.current.done(home, 'a', 'undo'); result.current.end(home); });
    expect(ids(result.current.page(home).pair.undo)).toEqual(['b']);
    expect(result.current.page(home).pair.redo).toEqual([]);
  });
});
