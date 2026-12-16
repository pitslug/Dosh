import { describe, expect, it } from 'vitest';
import { CHOOSE_DATE, CHOOSE_DESCRIPTION, CHOOSE_ONCE, choicesOf, columnsFrom, importedToast } from './fileImport';

const options = { hasHeadings: true, dateOrder: 'dayMonthYear' as const, reverseAmounts: false };

describe('the columns step’s selects', () => {
  it('make the columns with one index each and the number shown as width', () => {
    expect(columnsFrom(['skip', 'date', 'out', 'in', 'description', 'note'], options)).toEqual({
      columns: { hasHeadings: true, date: 1, amount: null, out: 2, in: 3, description: 4, note: 5, dateOrder: 'dayMonthYear', reverseAmounts: false, width: 6 },
    });
  });

  it('say what no columns can carry, in the mock-up’s words, and leave the rest to the server', () => {
    expect(columnsFrom(['amount', 'description'], options)).toEqual({ problem: CHOOSE_DATE });
    expect(columnsFrom(['date', 'amount'], options)).toEqual({ problem: CHOOSE_DESCRIPTION });
    expect(columnsFrom(['date', 'date', 'description'], options)).toEqual({ problem: CHOOSE_ONCE });
    // No amount at all is the server's to judge (its words), so it is sent.
    expect('columns' in columnsFrom(['date', 'description'], options)).toBe(true);
  });

  it('start from the server’s columns, a column beyond them left out', () => {
    expect(choicesOf({ hasHeadings: false, date: 0, amount: 1, out: null, in: null, description: 2, note: null, dateOrder: 'dayMonthYear', reverseAmounts: false, width: 3 }, 4))
      .toEqual(['date', 'amount', 'description', 'skip']);
    expect(choicesOf(null, 2)).toEqual(['skip', 'skip']);
  });
});

describe('the toast after an import', () => {
  it('counts what came in from the answer, singular and plural', () => {
    const r = { imported: 0, restored: 0, matched: 0, alreadyHere: 0, skippedFeed: 0, skippedZero: 0 };
    expect(importedToast({ ...r, imported: 3, restored: 1 })).toBe("4 transactions imported. They're waiting for approval.");
    expect(importedToast({ ...r, restored: 1 })).toBe("1 transaction imported. It's waiting for approval.");
    expect(importedToast({ ...r, imported: 2, matched: 1 })).toBe("2 transactions imported. They're waiting for approval. 1 transaction joined one you typed.");
  });
});
