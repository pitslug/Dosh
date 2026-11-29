/* Invented transactions for the Everyday account. amount in cents, negative = money out. state: u uncleared, c cleared, r reconciled. */
const OPENING = 124935;
const TXNS = [
  { d: '2026-11-27', payee: 'Harvest Lane Grocer', cat: 'Groceries', amt: -18420, state: 'r' },
  { d: '2026-11-30', payee: 'Transfer to Bills account', cat: 'Transfer', amt: -60000, state: 'r', transfer: true },
  { d: '2026-12-02', payee: 'Pay, Alex', cat: 'Unallocated', amt: 790000, state: 'c', memo: 'Matches expected pay' },
  { d: '2026-12-02', payee: 'Transfer to Offset', cat: 'Transfer', amt: -500000, state: 'c', transfer: true },
  { d: '2026-12-03', payee: 'Pay, Jordan', cat: 'Unallocated', amt: 245000, state: 'c', memo: 'Matches expected pay' },
  { d: '2026-12-04', payee: 'Saltbush Kitchen', cat: 'Eating out', amt: -14200, state: 'c' },
  { d: '2026-12-05', payee: 'Harvest Lane Grocer', cat: 'Split', amt: -25740, state: 'c', splits: [['Groceries', -21840], ['Household', -3900]] },
  { d: '2026-12-06', payee: 'Pier Fish and Chips', cat: 'Eating out', amt: -5850, state: 'c' },
  { d: '2026-12-07', payee: 'Coastline Fuel', cat: 'Fuel', amt: -9415, state: 'c' },
  { d: '2026-12-08', payee: 'Corner Fruit Shop', cat: 'Groceries', amt: -3460, state: 'u' },
  { d: '2026-12-09', payee: 'Southern Mobile', cat: 'Phones', amt: -6500, state: 'u', memo: 'Matches bill' },
  { d: '2026-12-09', payee: 'Harvest Lane Grocer', cat: '', amt: -16730, state: 'u', fresh: true },
  { d: '2026-12-10', payee: 'EFTPOS 4471 Bayside News', cat: '', amt: -1250, state: 'u', fresh: true },
  { d: '2026-12-10', payee: 'Evergas', cat: 'Gas', amt: -17130, state: 'u', flag: 'Bill expected $160.00, this is $11.30 more', fresh: true },
  { d: '2026-12-14', payee: 'Reelhouse', cat: 'Streaming', amt: -2299, expected: true, memo: 'Expected from bill' },
  { d: '2026-12-18', payee: 'Wattle Broadband', cat: 'Internet', amt: -8900, expected: true, memo: 'Expected from bill' },
];
