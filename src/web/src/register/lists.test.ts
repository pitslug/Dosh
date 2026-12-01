import { describe, expect, it } from 'vitest';
import type { Account, CategoryGroup } from '../api/types';
import { entryOptions, payeeOptions } from './entry';
import { categorySections, defaultHighlight, optionsOf, payeeSections } from './lists';

// Once something is typed, a list's highlight prefers an exact match of the typed text (case ignored) to an answer's
// label or its own name, then an answer that starts with it, then the first match. `Add "…"` is never an exact match.
const account = (id: string, name: string, group: Account['group'], paymentCategoryId: string | null = null): Account =>
  ({ id, name, group, paymentCategoryId, isClosed: false } as Account);
const accounts = [account('everyday', 'Everyday', 'cash'), account('mortgage', 'Home loan', 'loan', 'homeloan')];
const payees = [{ name: 'Corner Fruit Shop' }, { name: 'Fruit' }, { name: 'Home Hardware' }];
const opts = payeeOptions(accounts, 'everyday', payees);
const payeeHi = (q: string) => optionsOf(payeeSections(opts, q))[defaultHighlight(optionsOf(payeeSections(opts, q)), q)]?.label;

describe('the default highlight', () => {
  it('prefers an answer that starts with the text over an earlier one that only contains it', () => {
    expect(payeeHi('home')).toBe('Home Hardware');
  });
  it('prefers an exact name over an earlier payee containing it, and over Add', () => {
    expect(payeeHi('fruit')).toBe('Fruit');
    expect(payeeHi('FRUIT ')).toBe('Fruit');
  });
  it('falls back to the first match, and to Add when it is the only answer', () => {
    expect(payeeHi('ard')).toBe('Home Hardware');
    expect(payeeHi('zzz')).toBe('zzz');
    expect(defaultHighlight([], 'x')).toBe(-1);
  });
  it('in Category prefers a category whose own name is the text over an earlier one containing it', () => {
    const groups = [
      { id: 'g1', name: 'Bills', categories: [{ id: 'gasbottle', name: 'Gas bottle', items: [] }, { id: 'gas', name: 'Gas', items: [] }] },
    ] as unknown as CategoryGroup[];
    const options = entryOptions([
      { value: 'gasbottle', label: 'Bills: Gas bottle', group: 'Bills' }, { value: 'gas', label: 'Bills: Gas', group: 'Bills' },
    ] as Parameters<typeof entryOptions>[0]);
    const list = optionsOf(categorySections({ groups, options, q: 'gas' }));
    expect(list[defaultHighlight(list, 'gas')]?.label).toBe('Bills: Gas');
    const full = optionsOf(categorySections({ groups, options, q: 'bills: gas' }));
    expect(full[defaultHighlight(full, 'bills: gas')]?.label).toBe('Bills: Gas');
  });
});

describe('Split in the Category list (owner, 2 December 2026)', () => {
  const groups = [{ id: 'g1', name: 'Living', categories: [{ id: 'fuel', name: 'Fuel', items: [] }, { id: 'food', name: 'Groceries', items: [] }] }] as unknown as CategoryGroup[];
  const options = entryOptions([
    { value: 'fuel', label: 'Living: Fuel', group: 'Living' }, { value: 'food', label: 'Living: Groceries', group: 'Living' },
  ] as Parameters<typeof entryOptions>[0]);
  const listed = (q: string | null) => optionsOf(categorySections({ groups, options, q }));

  it('is a pinned last answer, shown whatever was typed', () => {
    for (const q of [null, 'fuel', 'zzz']) {
      const list = listed(q);
      expect(list[list.length - 1], String(q)).toMatchObject({ label: 'Split', pinned: true });
      expect(list.filter((o) => o.pinned)).toHaveLength(1);
    }
  });

  it('is highlighted only when the typed text names it, never as the first answer for text that matches nothing', () => {
    expect(defaultHighlight(listed('zzz'), 'zzz')).toBe(-1);
    expect(listed('spl')[defaultHighlight(listed('spl'), 'spl')]?.label).toBe('Split');
    expect(listed('split')[defaultHighlight(listed('split'), 'split')]?.label).toBe('Split');
    expect(listed('fu')[defaultHighlight(listed('fu'), 'fu')]?.label).toBe('Living: Fuel');
  });

  it('is not offered on a split line, nor where the answers leave it out (a transfer, a starting balance)', () => {
    expect(optionsOf(categorySections({ groups, options, q: null, line: true })).some((o) => o.label === 'Split')).toBe(false);
    const noSplit = options.filter((o) => o.choice.kind !== 'split');
    expect(optionsOf(categorySections({ groups, options: noSplit, q: null })).some((o) => o.pinned)).toBe(false);
  });
});

describe('typed "split" with a category of that name', () => {
  it('highlights the pinned Split for the whole word, and the category by its full name', () => {
    const groups = [{ id: 'g1', name: 'Living', categories: [{ id: 'sp', name: 'Split', items: [] }] }] as unknown as CategoryGroup[];
    const options = entryOptions([{ value: 'sp', label: 'Living: Split', group: 'Living' }] as Parameters<typeof entryOptions>[0]);
    const hi = (q: string) => { const list = optionsOf(categorySections({ groups, options, q })); return list[defaultHighlight(list, q)]; };
    expect(hi('split')).toMatchObject({ label: 'Split', pinned: true });
    expect(hi(' SPLIT ')).toMatchObject({ label: 'Split', pinned: true });
    expect(hi('living: split')?.label).toBe('Living: Split');
  });
});
