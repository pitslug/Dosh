import { describe, expect, it } from 'vitest';
import { fundAnswerMessage } from './fundFrom';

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
