import { describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { act, renderHook } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError } from '../../api/api';
import type { SignInProof } from '../../api/types';
import { keys } from '../../queries';
import { useGuarded } from './useGuarded';

const qc = new QueryClient();
function Wrapper({ children }: { children: ReactNode }) { return <QueryClientProvider client={qc}>{children}</QueryClientProvider>; }
const askPassword = () => new ApiError(403, 'Enter your current password to make this change.', 'password');

describe('a request held for a fresh sign-in', () => {
  it('is held when the server asks for proof, and resent with the typed password on Confirm', async () => {
    const send = vi.fn((proof?: SignInProof) => (proof ? Promise.resolve('saved') : Promise.reject(askPassword())));
    const done = vi.fn();
    const { result } = renderHook(() => useGuarded(), { wrapper: Wrapper });
    await act(async () => { await result.current.act(send, done); });
    expect(result.current.fresh.need).toBe('password');
    expect(result.current.holding()).toBe(true);
    act(() => result.current.fresh.setPassword('right'));
    await act(async () => { await result.current.retry(); });
    expect(send.mock.calls).toEqual([[undefined], [{ password: 'right' }]]);
    expect(done).toHaveBeenCalledWith('saved');
    expect(result.current.holding()).toBe(false);
    expect(result.current.fresh.password).toBe('');
  });

  it('resends with the code, or both, whichever the server asked for, and empties them (SPEC 4.45)', async () => {
    const send = vi.fn((proof?: SignInProof) => (proof ? Promise.resolve('saved') : Promise.reject(new ApiError(403, 'Both.', 'password_and_code'))));
    const { result } = renderHook(() => useGuarded(), { wrapper: Wrapper });
    await act(async () => { await result.current.act(send, vi.fn()); });
    expect(result.current.fresh.need).toBe('password_and_code');
    act(() => { result.current.fresh.setPassword('right'); result.current.fresh.setCode('123456'); });
    await act(async () => { await result.current.retry(); });
    expect(send.mock.calls).toEqual([[undefined], [{ password: 'right', code: '123456' }]]);
    expect([result.current.fresh.password, result.current.fresh.code]).toEqual(['', '']);
  });

  it('stays held after too many wrong codes, even when nothing had been asked yet: a form that sent its own code is asked for both', async () => {
    const send = vi.fn((proof?: SignInProof) => (proof ? Promise.resolve('saved') : Promise.reject(new ApiError(429, 'Too many.', null, 'second_factor_tries'))));
    const { result } = renderHook(() => useGuarded(), { wrapper: Wrapper });
    await act(async () => { await result.current.act(send, vi.fn()); });
    expect(result.current.holding()).toBe(true);
    expect([result.current.fresh.need, result.current.fresh.message]).toEqual(['password_and_code', 'Too many.']);
  });

  it('is dropped, and the proof box closed, when its form is edited or cancelled: Confirm then sends nothing', async () => {
    const send = vi.fn(() => Promise.reject(askPassword()));
    const { result } = renderHook(() => useGuarded(), { wrapper: Wrapper });
    await act(async () => { await result.current.act(send, vi.fn()); });
    act(() => result.current.drop());
    expect(result.current.fresh.need).toBeNull();
    expect(result.current.holding()).toBe(false);
    await act(async () => { expect(await result.current.retry()).toBe(false); });
    expect(send).toHaveBeenCalledTimes(1);
  });

  it('is not held when the server refuses for any other reason, and the reason is passed on', async () => {
    const refused = vi.fn();
    const { result } = renderHook(() => useGuarded(), { wrapper: Wrapper });
    await act(async () => { await result.current.act(() => Promise.reject(new ApiError(409, 'There must always be an administrator.')), vi.fn(), refused); });
    expect(result.current.holding()).toBe(false);
    expect(result.current.fresh.message).toBe('There must always be an administrator.');
    expect(refused).toHaveBeenCalledOnce();
  });

  it.each([['taken', true], ['refused for another reason', false]])('a change sent with a code and %s has the number of backup codes left read again, on screen or not', async (_, taken) => {
    const read = vi.fn(() => Promise.resolve({ state: 'on', backupCodesLeft: 3 }));
    await qc.fetchQuery({ queryKey: keys.secondFactor('u1'), queryFn: read });
    const send = (proof?: SignInProof) => (!proof ? Promise.reject(new ApiError(403, 'Code.', 'code')) : taken ? Promise.resolve('saved') : Promise.reject(new ApiError(409, 'Taken.')));
    const { result } = renderHook(() => useGuarded(), { wrapper: Wrapper });
    await act(async () => { await result.current.act(send, vi.fn()); });
    expect(read).toHaveBeenCalledTimes(1);
    act(() => result.current.fresh.setCode('abcd-efgh-jkmn-pqrs'));
    await act(async () => { await result.current.retry(); });
    expect(read).toHaveBeenCalledTimes(2);
  });
});
