import { describe, expect, it, vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { ApiError } from '../../api/api';
import { useGuarded } from './useGuarded';

const askPassword = () => new ApiError(403, 'Enter your current password to make this change.', 'password');

describe('a request held for a fresh sign-in', () => {
  it('is held when the server asks for proof, and resent with the typed password on Confirm', async () => {
    const send = vi.fn((pw?: string) => (pw ? Promise.resolve('saved') : Promise.reject(askPassword())));
    const done = vi.fn();
    const { result } = renderHook(() => useGuarded());
    await act(async () => { await result.current.act(send, done); });
    expect(result.current.fresh.need).toBe('password');
    expect(result.current.holding()).toBe(true);
    act(() => result.current.fresh.setPassword('right'));
    await act(async () => { await result.current.retry(); });
    expect(send.mock.calls).toEqual([[undefined], ['right']]);
    expect(done).toHaveBeenCalledWith('saved');
    expect(result.current.holding()).toBe(false);
    expect(result.current.fresh.password).toBe('');
  });

  it('is dropped, and the proof box closed, when its form is edited or cancelled: Confirm then sends nothing', async () => {
    const send = vi.fn(() => Promise.reject(askPassword()));
    const { result } = renderHook(() => useGuarded());
    await act(async () => { await result.current.act(send, vi.fn()); });
    act(() => result.current.drop());
    expect(result.current.fresh.need).toBeNull();
    expect(result.current.holding()).toBe(false);
    await act(async () => { expect(await result.current.retry()).toBe(false); });
    expect(send).toHaveBeenCalledTimes(1);
  });

  it('is not held when the server refuses for any other reason, and the reason is passed on', async () => {
    const refused = vi.fn();
    const { result } = renderHook(() => useGuarded());
    await act(async () => { await result.current.act(() => Promise.reject(new ApiError(409, 'There must always be an administrator.')), vi.fn(), refused); });
    expect(result.current.holding()).toBe(false);
    expect(result.current.fresh.message).toBe('There must always be an administrator.');
    expect(refused).toHaveBeenCalledOnce();
  });
});
