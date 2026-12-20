import type { AllAccountsRow } from '../../../web/src/api/types';
import { leftOf, lineCents, linesOf, newLine, overOf, splitFits, splitShows, startSplit, without, type Line } from './split';

const yes = () => true;
const typed = (...parts: [string, string | null][]): Line[] => parts.map(([id, text]) => newLine(id, text));
const cents = (lines: Line[], total: number) => lines.map((_, i) => lineCents(lines, i, total));
const row = (amountCents: number, ...splits: [string | null, number][]) => ({ amountCents, state: 'cleared', splits: splits.map(([categoryId, n], i) => ({ id: `l${i}`, categoryId, categoryName: categoryId, amountCents: n, memo: `note ${i}` })) }) as unknown as AllAccountsRow;

describe('a split', () => {
  it('starts with everything on the first category, which gives up what is typed for the others', () => {
    const lines = startSplit('groceries');
    expect(cents(lines, 16730)).toEqual([16730, 0]);
    expect(splitFits(lines, 16730, yes)).toBe(false);
    const on = [lines[0]!, { ...lines[1]!, id: 'household', text: '30' }];
    expect(cents(on, 16730)).toEqual([13730, 3000]);
    expect(leftOf(on, 16730)).toBe(0);
    expect(splitFits(on, 16730, yes)).toBe(true);
    expect(cents(on, 20000)).toEqual([17000, 3000]); // the whole changes: the first takes it up
  });
  it('says what is left, or too much, when every amount is typed', () => {
    const lines = typed(['a', '100'], ['b', '30']);
    expect(leftOf(lines, 16730)).toBe(3730);
    expect(splitFits(lines, 16730, yes)).toBe(false);
    expect(leftOf(typed(['a', '100'], ['b', '80']), 16730)).toBe(-1270);
    expect(splitFits(typed(['a', '100'], ['b', '67.30']), 16730, yes)).toBe(true);
  });
  it('never gives the first category nothing, or less, and says how far over the others are', () => {
    for (const [text, over] of [['167.30', 0], ['200', 3270]] as const) {
      const lines = typed(['a', null], ['b', text]);
      expect(splitFits(lines, 16730, yes)).toBe(false);
      expect(overOf(lines, 16730)).toBe(over);
    }
  });
  it('waits for a category the screen can name on each line, some money on each, and two lines', () => {
    expect(splitFits([newLine(null, null), newLine('b', '5')], 1000, yes)).toBe(false);
    expect(splitFits(typed(['a', null], ['b', '0']), 1000, yes)).toBe(false);
    expect(splitFits(typed(['a', null]), 1000, yes)).toBe(false);
    expect(splitFits(typed(['a', null], ['b', '5']), 1000, (l) => l.id !== 'b')).toBe(false);
  });
  it('still adds up when a line is taken away, whichever it is', () => {
    const lines = typed(['a', null], ['b', '30'], ['c', '20']);
    expect(cents(without(lines, 1), 10000)).toEqual([8000, 2000]);
    expect(cents(without(lines, 0), 10000)).toEqual([8000, 2000]); // b takes the rest now
    expect(leftOf(without(lines, 0), 10000)).toBe(0);
  });
  it('opens a stored one with the amounts and notes it has', () => {
    const lines = linesOf(row(-16730, ['a', -13730], ['b', -3000]))!;
    expect(cents(lines, 16730)).toEqual([13730, 3000]);
    expect(lines.map((l) => l.memo)).toEqual(['note 0', 'note 1']);
    expect(splitFits(lines, 16730, yes)).toBe(true);
    expect(linesOf(row(-16730))).toBeNull();
  });
  it('shows only a stored one that it can show as it is', () => {
    expect(splitShows(row(-100, ['a', -60], ['b', -40]))).toBe(true);
    expect(splitShows(row(100, ['a', 60], ['b', 40]))).toBe(true);
    expect(splitShows(row(-100, ['a', -160], ['b', 60]))).toBe(false); // a refund within a purchase
    expect(splitShows(row(-100, ['a', -60], [null, -40]))).toBe(false);
    expect(splitShows(row(-100, ['a', -100], ['b', 0]))).toBe(false);
    expect(splitShows({ ...row(-100, ['a', -60], ['b', -40]), state: 'reconciled' })).toBe(false);
    expect(splitShows({ ...row(-100), state: 'reconciled' })).toBe(true); // not split at all
  });
});
