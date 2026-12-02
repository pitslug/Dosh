import { afterEach, describe, expect, it } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { loadColumnWidths, saveColumnWidths } from '../../register/columns';
import { useColumnWidths } from './useColumnWidths';

afterEach(() => localStorage.clear());

describe('column widths shared by the two registers', () => {
  it('count and reset only the columns the register on screen draws', () => {
    saveColumnWidths('b1', { account: 200, run: 150 });
    const register = renderHook(() => useColumnWidths('b1', 'account'));
    const all = renderHook(() => useColumnWidths('b1', 'all'));
    // Each counts its own column: Running total for the account register, Account for All accounts.
    expect(register.result.current.changed).toBe(true);
    expect(all.result.current.changed).toBe(true);
    act(() => all.result.current.reset());
    expect(loadColumnWidths('b1')).toEqual({ run: 150 });
    const fresh = renderHook(() => useColumnWidths('b1', 'all'));
    expect(fresh.result.current.changed).toBe(false);
    // One register is on screen at a time: the account page, opened next, reads what All accounts left.
    const next = renderHook(() => useColumnWidths('b1', 'account'));
    act(() => next.result.current.reset());
    expect(loadColumnWidths('b1')).toEqual({});
  });

  it('do not call the account register changed for an All accounts column alone', () => {
    saveColumnWidths('b1', { account: 200 });
    expect(renderHook(() => useColumnWidths('b1', 'account')).result.current.changed).toBe(false);
  });
});
