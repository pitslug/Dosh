import { describe, expect, it } from 'vitest';
import type { ProfitLossReport } from '../api/types';
import { profitLossCsv, toCsv } from './csv';

const TAB = String.fromCharCode(9);
const CR = String.fromCharCode(13);

describe('toCsv', () => {
  it('quotes every cell and doubles a quote (RFC 4180), lines ending CRLF', () => {
    expect(toCsv([['Groceries', 'Say "hi", then'], ['']])).toBe('"Groceries","Say ""hi"", then"\r\n""\r\n');
  });

  it('prefixes a name beginning =, +, -, @, a tab or a carriage return with an apostrophe', () => {
    const names = ['=SUM(A1:A9)', '+61 400', '-1', '@cmd', `${TAB}Tabbed`, `${CR}Return`];
    expect(toCsv([names])).toBe(`"'=SUM(A1:A9)","'+61 400","'-1","'@cmd","'${TAB}Tabbed","'${CR}Return"\r\n`);
    expect(toCsv([['Fish = chips', "'Quoted", ' =x']])).toBe(`"Fish = chips","'Quoted"," =x"\r\n`);
  });

  it('writes figures as digits only: a leading minus and a decimal point, no symbol or separator', () => {
    expect(toCsv([[{ cents: -123456789 }, { cents: 5 }, { cents: 0 }, { cents: 100000 }, { cents: null }]]))
      .toBe('"-1234567.89","0.05","0.00","1000.00",""\r\n');
  });
});

describe('profitLossCsv', () => {
  const report: ProfitLossReport = {
    from: '2026-11-15', to: '2026-12-10', accountIds: ['a'], cut: false,
    months: [{ month: '2026-11', whole: false }, { month: '2026-12', whole: false }],
    income: { rows: [{ key: 'p1', name: '=Pay', months: [100, 200], totalCents: 999, averageCents: 7 }], months: [100, 200], totalCents: 301, averageCents: null },
    spending: {
      groups: [{ groupId: 'g', name: 'Bills', months: [50, 60], totalCents: 110, averageCents: null, categories: [
        { key: 'u', name: 'Utilities', months: [50, 60], totalCents: 110, averageCents: null, items: [
          { key: 'p', name: 'Power', months: [50, 60], totalCents: 110, averageCents: null, items: null },
        ] },
      ] }],
      uncategorised: { key: 'uncategorised', months: [1, -2], totalCents: -1, averageCents: null },
      months: [51, 58], totalCents: 109, averageCents: null,
    },
    net: { months: [49, 142], totalCents: -5, averageCents: 12345 },
  };

  it('writes every row of the table, expanded, with the server’s figures, never its own sums', () => {
    const lines = profitLossCsv(report).split('\r\n');
    expect(lines[0]).toBe('"Section","Payee or group","Category","Line item","From 15 Nov 2026","To 10 Dec 2026","Total","Average (whole months)"');
    expect(lines.slice(1)).toEqual([
      `"Income","'=Pay","","","1.00","2.00","9.99","0.07"`,
      '"Total income","","","","1.00","2.00","3.01",""',
      '"Spending","Bills","","","0.50","0.60","1.10",""',
      '"Spending","Bills","Utilities","","0.50","0.60","1.10",""',
      '"Spending","Bills","Utilities","Power","0.50","0.60","1.10",""',
      '"Spending","Uncategorised","","","0.01","-0.02","-0.01",""',
      '"Total spending","","","","0.51","0.58","1.09",""',
      '"Net","","","","0.49","1.42","-0.05","123.45"',
      '',
    ]);
  });
});
