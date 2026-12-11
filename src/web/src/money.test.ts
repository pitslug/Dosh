import { describe, expect, it } from 'vitest';
import { formatMoney, parseAmountEntry, parseRateBasisPoints, parseSignedRateBasisPoints, centsToEntry } from './money';

const MINUS = '−';

describe('formatMoney', () => {
  it('formats positive cents with dollars and two decimals', () => {
    expect(formatMoney(116720)).toBe('$1,167.20');
  });
  it('formats zero', () => {
    expect(formatMoney(0)).toBe('$0.00');
  });
  it('pads single-digit cents', () => {
    expect(formatMoney(105)).toBe('$1.05');
    expect(formatMoney(7)).toBe('$0.07');
  });
  it('uses the real minus sign, not a hyphen, before the dollar sign', () => {
    expect(formatMoney(-4550)).toBe(`${MINUS}$45.50`);
    expect(formatMoney(-4550)).not.toContain('-');
  });
  it('groups thousands the Australian way', () => {
    expect(formatMoney(78000000)).toBe('$780,000.00');
    expect(formatMoney(-41230000)).toBe(`${MINUS}$412,300.00`);
  });
  it('drops cents when asked for whole dollars, truncating like the mock-up', () => {
    expect(formatMoney(245000, true)).toBe('$2,450');
    expect(formatMoney(2299, true)).toBe('$22');
    expect(formatMoney(-36550, true)).toBe(`${MINUS}$365`);
  });
});

describe('parseAmountEntry', () => {
  it('replaces with a plain amount', () => {
    expect(parseAmountEntry('450', 6000)).toBe(45000);
    expect(parseAmountEntry('23.15', 6000)).toBe(2315);
  });
  it('adds to the current amount with a leading plus', () => {
    expect(parseAmountEntry('+23.15', 6000)).toBe(8315);
  });
  it('subtracts from the current amount with a leading minus', () => {
    expect(parseAmountEntry('-10', 6000)).toBe(5000);
  });
  it('multiplies and divides the current amount', () => {
    expect(parseAmountEntry('*2', 6000)).toBe(12000);
    expect(parseAmountEntry('/2', 6000)).toBe(3000);
  });
  it('treats a sum that starts with a number as a replacement', () => {
    expect(parseAmountEntry('400+50', 6000)).toBe(45000);
  });
  it('adds decimals exactly, with no floating-point drift', () => {
    expect(parseAmountEntry('0.1+0.2', 0)).toBe(30);
    expect(parseAmountEntry('+0.1', 20)).toBe(30);
    expect(parseAmountEntry('1.1*3', 0)).toBe(330);
  });
  it('respects operator precedence and brackets', () => {
    expect(parseAmountEntry('10+2*3', 0)).toBe(1600);
    expect(parseAmountEntry('(10+2)*3', 0)).toBe(3600);
    expect(parseAmountEntry('*(1+1)', 2500)).toBe(5000);
  });
  it('rounds a division to the nearest cent, half away from zero', () => {
    expect(parseAmountEntry('10/3', 0)).toBe(333);
    expect(parseAmountEntry('20/3', 0)).toBe(667);
    expect(parseAmountEntry('0.005', 0)).toBe(1);
    expect(parseAmountEntry('-0.005', 0)).toBe(-1);
    expect(parseAmountEntry('/3', 100)).toBe(33);
  });
  it('ignores dollar signs, thousands separators, spaces and a leading equals sign', () => {
    expect(parseAmountEntry('$1,234.50', 0)).toBe(123450);
    expect(parseAmountEntry(' 400 + 50 ', 0)).toBe(45000);
    expect(parseAmountEntry('=400+50', 0)).toBe(45000);
  });
  it('accepts numbers written with a leading or trailing point', () => {
    expect(parseAmountEntry('.5', 0)).toBe(50);
    expect(parseAmountEntry('5.', 0)).toBe(500);
  });
  it('can take an amount below zero', () => {
    expect(parseAmountEntry('-50', 2000)).toBe(-3000);
    expect(parseAmountEntry('0-50', 2000)).toBe(-5000);
  });
  it('allows a negative operand after an operator', () => {
    expect(parseAmountEntry('5*-2', 0)).toBe(-1000);
  });
  it('returns null for anything it cannot read', () => {
    for (const bad of ['', '   ', 'abc', '.', '1..2', '1.2.3', '+', '*', '2+', '(2', '2)', '()', '2**3', '2//3', '1e5', 'alert(1)', '2;3', '0x10', 'Infinity']) {
      expect(parseAmountEntry(bad, 6000), bad).toBeNull();
    }
  });
  it('returns null for division by zero', () => {
    expect(parseAmountEntry('5/0', 0)).toBeNull();
    expect(parseAmountEntry('/0', 6000)).toBeNull();
    expect(parseAmountEntry('5/(1-1)', 0)).toBeNull();
  });
  it('returns null for results beyond safe integer cents', () => {
    expect(parseAmountEntry('99999999999999999', 0)).toBeNull();
  });
  it('never calls eval or Function', () => {
    const before = globalThis.Function;
    let called = false;
    globalThis.Function = new Proxy(before, { apply() { called = true; throw new Error('no'); }, construct() { called = true; throw new Error('no'); } });
    try {
      expect(parseAmountEntry('+23.15', 6000)).toBe(8315);
    } finally {
      globalThis.Function = before;
    }
    expect(called).toBe(false);
  });
});

describe('parseRateBasisPoints', () => {
  it('reads a percentage to basis points', () => {
    expect(parseRateBasisPoints('5.50')).toBe(550);
    expect(parseRateBasisPoints('5.5')).toBe(550);
    expect(parseRateBasisPoints('6')).toBe(600);
    expect(parseRateBasisPoints(' 6.25% ')).toBe(625);
  });
  it('rejects sums, negatives, more than two decimals and junk', () => {
    for (const bad of ['', '5+1', '-5', '5.555', 'abc', '.']) expect(parseRateBasisPoints(bad), bad).toBeNull();
  });
});

describe('parseAmountEntry limits', () => {
  it('reads commas only as thousands separators', () => {
    expect(parseAmountEntry('1,250.50', 0)).toBe(125050);
    expect(parseAmountEntry('12,345,678', 0)).toBe(1234567800);
    expect(parseAmountEntry('1,000+2,500', 0)).toBe(350000);
    for (const bad of ['1,5', '12,34', '1,2345', ',500', '1,000,00', '1.000,50']) expect(parseAmountEntry(bad, 0), bad).toBeNull();
  });
  it('refuses input longer than 64 characters, so deep nesting cannot throw', () => {
    const deep = '('.repeat(5000) + '1' + ')'.repeat(5000);
    expect(() => parseAmountEntry(deep, 0)).not.toThrow();
    expect(parseAmountEntry(deep, 0)).toBeNull();
    expect(parseAmountEntry('1+'.repeat(40) + '1', 0)).toBeNull();
    expect(parseAmountEntry('('.repeat(20) + '1' + ')'.repeat(20), 0)).toBe(100);
    expect(parseRateBasisPoints('5'.repeat(65))).toBeNull();
  });
});

describe('centsToEntry', () => {
  it('shows cents as a plain editable amount', () => {
    expect(centsToEntry(160000)).toBe('1600.00');
    expect(centsToEntry(-4550)).toBe('-45.50');
    expect(centsToEntry(5)).toBe('0.05');
  });
});

describe('parseSignedRateBasisPoints', () => {
  it('reads one leading minus, either sign, before a rate the unsigned parser reads, and nothing else', () => {
    expect(parseSignedRateBasisPoints('2.5')).toBe(250);
    expect(parseSignedRateBasisPoints('-2.5%')).toBe(-250);
    expect(parseSignedRateBasisPoints('- 2.5')).toBe(-250);
    expect(parseSignedRateBasisPoints('\u22121')).toBe(-100);
    expect(parseSignedRateBasisPoints('--1')).toBeNull();
    expect(parseSignedRateBasisPoints('-')).toBeNull();
    expect(parseSignedRateBasisPoints('-abc')).toBeNull();
    expect(parseSignedRateBasisPoints('\u22120')).toBe(0);
    expect(Object.is(parseSignedRateBasisPoints('\u22120'), -0)).toBe(false);
  });
});
