import { describe, expect, it } from 'vitest';
import { fundAnswerMessage, untilPayMessage } from './fundFrom';

const name = (id: string) => ({ g: 'Groceries', w: 'Water' }[id] ?? id);
const none = { allocatedCents: 0, funded: [], leftShort: [] };

describe('the words after Fund it', () => {
  it('say the source is itself short when nothing was funded from it and the server says it is short', () => {
    expect(fundAnswerMessage({ ...none, sourceUnderfundedCents: 30000 }, name, 'Holiday'))
      .toBe('Holiday is itself short by $300.00, so it has nothing spare to give.');
  });

  it('say nothing was underfunded when the source is not short, or there is no source', () => {
    expect(fundAnswerMessage({ ...none, sourceUnderfundedCents: 0 }, name, 'Holiday')).toBe('Nothing was underfunded.');
    expect(fundAnswerMessage({ ...none, sourceUnderfundedCents: null }, name)).toBe('Nothing was underfunded.');
    expect(fundAnswerMessage(none, name)).toBe('Nothing was underfunded.');
  });

  it('keep the usual words when something was funded or is left short, whatever the source holds', () => {
    expect(fundAnswerMessage({ allocatedCents: 1000, funded: [{ categoryId: 'g', amountCents: 1000 }], leftShort: [], sourceUnderfundedCents: 500 }, name, 'Holiday'))
      .toBe('Allocated $10.00 across 1 category from Holiday.');
    expect(fundAnswerMessage({ allocatedCents: 0, funded: [], leftShort: [{ categoryId: 'w', amountCents: 200 }], sourceUnderfundedCents: 500 }, name, 'Holiday'))
      .toBe('Nothing spare in Holiday to give. Still short: Water by $2.00.');
  });
});

describe('the words after Fund until next pay', () => {
  const through = '2026-12-16';
  const groceries = { categoryId: 'g', amountCents: 1000 };

  it('say what was allocated, from where and through which day, then what is still short', () => {
    expect(untilPayMessage({ allocatedCents: 1000, funded: [groceries], leftShort: [], through }, name))
      .toBe('Allocated $10.00 across 1 category, through Wed, 16 Dec.');
    expect(untilPayMessage({ allocatedCents: 3000, funded: [groceries, { categoryId: 'w', amountCents: 2000 }], leftShort: [], through }, name, 'Holiday'))
      .toBe('Allocated $30.00 across 2 categories from Holiday, through Wed, 16 Dec.');
    expect(untilPayMessage({ allocatedCents: 1000, funded: [groceries], leftShort: [{ categoryId: 'w', amountCents: 200 }], through }, name))
      .toBe('Allocated $10.00 across 1 category, through Wed, 16 Dec. Still short: Water by $2.00.');
  });

  it('say there was nothing to give, or nothing to fund, from the whole answer', () => {
    expect(untilPayMessage({ allocatedCents: 0, funded: [], leftShort: [{ categoryId: 'w', amountCents: 200 }], through }, name))
      .toBe('Nothing left in Unallocated to give. Still short: Water by $2.00.');
    expect(untilPayMessage({ allocatedCents: 0, funded: [], leftShort: [{ categoryId: 'w', amountCents: 200 }], through }, name, 'Holiday'))
      .toBe('Nothing spare in Holiday to give. Still short: Water by $2.00.');
    expect(untilPayMessage({ ...none, through }, name)).toBe('Nothing to fund until the next pay.');
  });

  it('are composed from the answer’s fields, never by splicing another message’s text', () => {
    const files = import.meta.glob<string>('./fundFrom.ts', { query: '?raw', import: 'default', eager: true });
    const source = Object.values(files)[0] ?? '';
    const body = source.slice(source.indexOf('export function untilPayMessage'));
    expect(body).not.toBe('');
    expect(body).not.toMatch(/\.replace\(|fundMessage\(/);
  });
});
