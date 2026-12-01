/* Invented transactions for the Everyday account. amount in cents, negative = money out. state: u uncleared, c cleared, r reconciled.
   The rows at the end give two payees a history of two or three categories each (the Category list's Suggested section),
   and one row a hidden category (Daycare). OPENING carries their amounts, so every balance is as it was. */
const OPENING = 199880;
const TXNS = [
  { d: '2026-11-27', payee: 'Harvest Lane Grocer', cat: 'Groceries', amt: -18420, state: 'r' },
  { d: '2026-11-30', payee: 'Transfer to Bills account', cat: 'Transfer', amt: -60000, state: 'r', transfer: true },
  { d: '2026-12-02', payee: 'Pay, Alex', cat: 'Unallocated', amt: 790000, state: 'c' },
  { d: '2026-12-02', payee: 'Transfer to Offset', cat: 'Transfer', amt: -500000, state: 'c', transfer: true },
  { d: '2026-12-03', payee: 'Pay, Jordan', cat: 'Unallocated', amt: 245000, state: 'c' },
  { d: '2026-12-04', payee: 'Saltbush Kitchen', cat: 'Eating out', amt: -14200, state: 'c' },
  { d: '2026-12-05', payee: 'Harvest Lane Grocer', cat: 'Split', amt: -25740, state: 'c', splits: [['Groceries', -21840], ['Household', -3900]] },
  { d: '2026-12-06', payee: 'Pier Fish and Chips', cat: 'Eating out', amt: -5850, state: 'c' },
  { d: '2026-12-07', payee: 'Coastline Fuel', cat: 'Fuel', amt: -9415, state: 'c' },
  { d: '2026-12-08', payee: 'Corner Fruit Shop', cat: 'Groceries', amt: -3460, state: 'u' },
  { d: '2026-12-09', payee: 'Southern Mobile', cat: 'Phones', amt: -6500, state: 'u' },
  { d: '2026-12-09', payee: 'Harvest Lane Grocer', cat: '', amt: -16730, state: 'u', fresh: true },
  { d: '2026-12-10', payee: 'EFTPOS 4471 Bayside News', cat: '', amt: -1250, state: 'u', fresh: true },
  { d: '2026-12-10', payee: 'Evergas', cat: 'Gas', amt: -17130, state: 'u', fresh: true, memo: 'Quarterly bill to 30 November, invented account 0000 0000, supply and usage charges' },
  { d: '2026-11-13', payee: 'Harvest Lane Grocer', cat: 'Christmas and gifts', amt: -4680, state: 'r', memo: 'Advent calendars' },
  { d: '2026-11-14', payee: 'Coastal Variety Store', cat: 'Household', amt: -3215, state: 'r' },
  { d: '2026-11-20', payee: 'Harvest Lane Grocer', cat: 'Groceries', amt: -15960, state: 'r' },
  { d: '2026-11-21', payee: 'Coastal Variety Store', cat: 'Christmas and gifts', amt: -6400, state: 'r' },
  { d: '2026-11-28', payee: 'Coastal Variety Store', cat: 'Household', amt: -2190, state: 'r' },
  { d: '2026-12-01', payee: 'Little Steps Early Learning', cat: 'Daycare', amt: -42500, state: 'c' },
];
