import { afterEach, describe, expect, it } from 'vitest';
import { registerColumnsKey } from '../budgets/paths';
import { clampColumn, COLUMN_MAX, columnStyle, keyStep, loadColumnWidths, readColumnWidths, RESIZABLE, saveColumnWidths, withWidth } from './columns';

afterEach(() => localStorage.clear());

const floor = (id: string) => RESIZABLE.find((c) => c.id === id)?.floor ?? NaN;

describe('the register\'s resizable columns', () => {
  it('are Date, Payee, Category, Out, In and Running total, and Account on All accounts; Note takes what is left and has no handle', () => {
    expect(RESIZABLE.map((c) => [c.id, c.label, c.in.join(' ')])).toEqual([
      ['date', 'Date', 'account all'], ['account', 'Account', 'all'], ['payee', 'Payee', 'account all'], ['category', 'Category', 'account all'],
      ['out', 'Out', 'account all'], ['in', 'In', 'account all'], ['run', 'Running total', 'account'],
    ]);
  });
  it('give the account register no Account width, and All accounts no running total, each with its own least width', () => {
    expect(columnStyle({ account: 200, payee: 300 })).toEqual(columnStyle({ payee: 300 }));
    const all = columnStyle({ account: 200, payee: 300, run: 500 }, false, 'all');
    expect(all['--col-account']).toBe('200px');
    expect(all['--col-run']).toBeUndefined();
    // Check box 40, link icon 28, state 132, Note's floor 80, Date 100, Account 200, Payee 300, Category's floor 80, Out and In 104 each.
    expect(all['--reg-min']).toBe(`${40 + 28 + 132 + 80 + 100 + 200 + 300 + 80 + 104 + 104}px`);
  });
  it('never go below what the edit row needs: the date box, and about 80 px for the rest', () => {
    expect(floor('date')).toBe(96);
    for (const id of ['payee', 'category', 'out', 'in', 'run']) expect(floor(id), id).toBe(80);
  });
  it('clamp a width to the column\'s floor and the maximum, in whole pixels', () => {
    expect(clampColumn('date', 20)).toBe(96);
    expect(clampColumn('payee', 200.6)).toBe(201);
    expect(clampColumn('note' as never, 200)).toBe(200);
    expect(clampColumn('out', 99999)).toBe(COLUMN_MAX);
  });
  it('move by 8 px on an arrow, 32 with Shift, and to the floor on Home; other keys do nothing', () => {
    expect(keyStep('ArrowRight', false)).toBe(8);
    expect(keyStep('ArrowLeft', false)).toBe(-8);
    expect(keyStep('ArrowRight', true)).toBe(32);
    expect(keyStep('ArrowLeft', true)).toBe(-32);
    expect(keyStep('Home', false)).toBe('floor');
    expect(keyStep('n', false)).toBeNull();
  });
  it('set each stored width as a custom property the header reads, and nothing for a column left as it was', () => {
    expect(columnStyle({ date: 150, payee: 300 })).toMatchObject({ '--col-date': '150px', '--col-payee': '300px' });
    expect(Object.keys(columnStyle({ date: 150 }))).not.toContain('--col-payee');
    expect(columnStyle({})).toEqual({});
  });
  it('make the table at least wide enough that Note keeps its 80 px, so it scrolls sideways rather than crushing Note', () => {
    // Box 40 + link icon 28 + Note 80 + state 40 + Date 150 + Payee 300 + Category (unset, its floor) 80 + Out 112 + In 112 + Running total 120.
    expect(columnStyle({ date: 150, payee: 300 })['--reg-min']).toBe('1062px');
    // Payee left as it was is 22% of the table: the rest is 78% of it.
    expect(columnStyle({ category: 102 })['--reg-min']).toBe('960px');
    expect(columnStyle({ category: 400, out: 300 })['--reg-min']).toBe(`${Math.ceil((40 + 28 + 80 + 40 + 100 + 400 + 300 + 112 + 120) / 0.78)}px`);
    // With the running total hidden it takes nothing and the state column takes 152 px.
    expect(columnStyle({ payee: 300, run: 80 }, false)['--reg-min']).toBe(`${40 + 28 + 80 + 152 + 100 + 300 + 80 + 112 + 112}px`);
    expect(columnStyle({ payee: 600, category: 300 }, false)['--reg-min']).toBe(`${40 + 28 + 80 + 152 + 100 + 600 + 300 + 112 + 112}px`);
  });
  it('leave a column out once it is set back to its usual fixed width, so nothing differs from the defaults', () => {
    expect(withWidth({}, 'date', 140)).toEqual({ date: 140 });
    expect(withWidth({ date: 140 }, 'date', 100)).toEqual({});
    expect(withWidth({ payee: 300 }, 'out', 112)).toEqual({ payee: 300 });
    expect(withWidth({}, 'payee', 50)).toEqual({ payee: 80 });
  });
});

describe('stored column widths', () => {
  it('are read only when each is a finite number within the column\'s floor and the maximum', () => {
    expect(readColumnWidths(JSON.stringify({ date: 150, payee: 300.4, category: 79, out: 'wide', in: 1e9, run: null, note: 200, extra: 5 })))
      .toEqual({ date: 150, payee: 300 });
    expect(readColumnWidths(JSON.stringify({ date: Number.MAX_VALUE }))).toEqual({});
    expect(readColumnWidths('not json')).toEqual({});
    expect(readColumnWidths('[150]')).toEqual({});
    expect(readColumnWidths('null')).toEqual({});
    expect(readColumnWidths(null)).toEqual({});
  });
  it('live under one key per budget, shared by its registers, and an empty set removes the key', () => {
    saveColumnWidths('b1', { date: 160 });
    expect(localStorage.getItem(registerColumnsKey('b1'))).toBe(JSON.stringify({ date: 160 }));
    expect(loadColumnWidths('b1')).toEqual({ date: 160 });
    expect(loadColumnWidths('b2')).toEqual({});
    expect(registerColumnsKey('b1')).not.toBe(registerColumnsKey('b2'));
    saveColumnWidths('b1', {});
    expect(localStorage.getItem(registerColumnsKey('b1'))).toBeNull();
  });
});
