import { describe, expect, it } from 'vitest';
import type { SimulationInputs, SimulationStart } from '../api/types';
import { blankForm, bodyOf, formOf, refreshed, refreshWords, type SimForm } from './form';

const example: SimulationInputs = {
  balanceCents: 65_000_000, rateBasisPoints: 610, frequency: 'fortnightly', startDate: '2026-12-10', firstRepayment: null,
  termMonths: 324, minimumCents: null, offsetCents: 4_000_000, offsetMonthlyCents: -150_000, repaymentCents: 210_000,
  lumpSums: [{ date: '2027-07-15', cents: 1_500_000 }], rateChanges: [{ date: '2027-12-10', rateBasisPoints: 585, fromLoan: false }],
  advanced: false, repaymentGrowthBp: 500, offsetGrowthBp: 0,
  bonus: { cents: 1_000_000, firstDate: '2027-09-15', growthBp: 500, to: 'loan' },
  redraws: [{ date: '2028-12-10', cents: 12_000_000 }],
  property: { valueCents: 110_000_000, growthBp: -150 },
  headroom: { cents: 20_000_000, maxLvrBp: 8000, byDate: null },
  recycling: { on: true, shareBp: 10_000, fixedYearCents: 0, maxLvrBp: 8000, rateBasisPoints: null, yieldBp: 400, growthBp: 400, taxBp: 4700 },
};

const body = (f: SimForm) => {
  const b = bodyOf(f);
  if (!('body' in b)) throw new Error(b.unreadable);
  return b.body;
};

describe('the inputs as a body', () => {
  it('reads back exactly the inputs it was opened from, Advanced parts included while Simple is on', () => {
    expect(body(formOf(example))).toEqual(example);
  });

  it('reads money with the sum parser and rates with the rate parser', () => {
    const f = { ...formOf(example), balance: '600,000+50,000', rate: '6.1%', repayment: '' };
    const b = body(f);
    expect(b.balanceCents).toBe(65_000_000);
    expect(b.rateBasisPoints).toBe(610);
    expect(b.repaymentCents).toBeNull();
  });

  it('reads a growth that may be negative with a leading minus', () => {
    const b = body({ ...formOf(example), advanced: true, propGrowth: '-2.5', drGrowth: '−1' });
    expect(b.property?.growthBp).toBe(-250);
    expect(b.recycling?.growthBp).toBe(-100);
  });

  it('reads repayment, offset money and bonus growth with a leading minus, so the server says the range', () => {
    const b = body({ ...formOf(example), advanced: true, repGrowth: '-1', offGrowth: '-0.5', bonusGrowth: '-2' });
    expect([b.repaymentGrowthBp, b.offsetGrowthBp, b.bonus?.growthBp]).toEqual([-100, -50, -200]);
  });

  it('names a box it cannot read, and sends nothing', () => {
    expect(bodyOf({ ...formOf(example), balance: 'lots' })).toEqual({ unreadable: 'The balance owing could not be read.' });
    expect(bodyOf({ ...formOf(example), rate: 'six' })).toEqual({ unreadable: 'The interest rate could not be read.' });
  });

  it('in Simple, a box it cannot read among the Advanced ones refuses nothing and is sent empty', () => {
    const b = body({ ...formOf(example), repGrowth: 'fast' });
    expect(b.repaymentGrowthBp).toBeNull();
    expect(bodyOf({ ...formOf(example), advanced: true, repGrowth: 'fast' })).toEqual({ unreadable: 'The repayment growth could not be read.' });
  });

  it('sends the remaining term or the minimum, whichever is chosen', () => {
    const byTerm = blankForm('2026-12-10');
    expect(body({ ...byTerm, termYears: '25', termMonths: '6', minimum: '999' })).toMatchObject({ termMonths: 306, minimumCents: null });
    expect(body({ ...byTerm, by: 'minimum', minimum: '2,500.00' })).toMatchObject({ termMonths: null, minimumCents: 250_000 });
  });

  it('leaves out a list row with nothing in it', () => {
    const f = { ...formOf(example), lumps: [...formOf(example).lumps, { date: '', amount: '' }] };
    expect(body(f).lumpSums).toHaveLength(1);
  });
});

describe('Refresh from a loan', () => {
  const start = (over: Partial<SimulationInputs>, missing: SimulationStart['missing'] = []): SimulationStart => ({
    inputs: { ...example, balanceCents: 41_230_000, rateBasisPoints: 550, frequency: 'monthly', startDate: '2026-12-10', firstRepayment: '2026-12-21',
      termMonths: null, minimumCents: 320_000, offsetCents: 2_150_000, offsetMonthlyCents: 85_000,
      rateChanges: [{ date: '2027-02-01', rateBasisPoints: 535, fromLoan: true }], ...over },
    missing,
  });

  it('replaces only the balance, rate, start, first repayment, offset balance and the rate changes from the loan', () => {
    const typed: SimForm = { ...formOf(example), by: 'minimum', minimum: '3,500.00', freq: 'weekly', offsetMonthly: '10.00',
      rates: [{ date: '2027-06-01', rate: '5.00', fromLoan: false }, { date: '2027-01-01', rate: '9.00', fromLoan: true }] };
    const { form, changed } = refreshed(typed, start({}));
    expect(form.balance).toBe('412,300.00');
    expect(form.rate).toBe('5.50');
    expect(form.first).toBe('2026-12-21');
    expect(form.offset).toBe('21,500.00');
    expect(form.rates).toEqual([{ date: '2027-02-01', rate: '5.35', fromLoan: true }, { date: '2027-06-01', rate: '5.00', fromLoan: false }]);
    // Typed: kept.
    expect(form.minimum).toBe('3,500.00');
    expect(form.by).toBe('minimum');
    expect(form.freq).toBe('weekly');
    expect(form.offsetMonthly).toBe('10.00');
    expect(form.repayment).toBe(typed.repayment);
    expect(changed).toEqual(['balance', 'rate', 'first repayment', 'offset balance', 'rate changes']);
    expect(refreshWords(changed, 'Home loan')).toBe('Balance, rate, first repayment, offset balance and rate changes refreshed from Home loan.');
  });

  it('puts an empty first repayment in, and leaves a missing rate or offset as it was', () => {
    const typed: SimForm = { ...formOf(example), first: '2026-12-20' };
    const { form } = refreshed(typed, start({ firstRepayment: null, rateBasisPoints: null, offsetCents: null }, ['rate', 'offset']));
    expect(form.first).toBe('');
    expect(form.rate).toBe(typed.rate);
    expect(form.offset).toBe(typed.offset);
  });

  it('says when nothing has changed', () => {
    const once = refreshed(formOf(example), start({})).form;
    const again = refreshed(once, start({}));
    expect(again.changed).toEqual([]);
    expect(refreshWords(again.changed, 'Home loan')).toBe('Nothing has changed on Home loan.');
    expect(refreshWords(['balance', 'rate'], 'Home loan')).toBe('Balance and rate refreshed from Home loan.');
  });
});
