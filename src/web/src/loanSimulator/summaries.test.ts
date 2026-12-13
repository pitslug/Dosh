import { describe, expect, it } from 'vitest';
import { exampleInputs } from '../api/fixtures/loanSimulator';
import { formOf, type SimForm } from './form';
import { detailsSummary, strategySummary } from './summaries';

const form = (change: Partial<SimForm> = {}): SimForm => ({ ...formOf(exampleInputs()), ...change });

describe('a folded group says back what was typed', () => {
  it('Loan details, as the spec words it', () => {
    expect(detailsSummary(form())).toBe('$650,000.00 at 6.10%, paid fortnightly');
  });

  it('a rate typed with a percent sign gets one percent sign', () => {
    expect(detailsSummary(form({ rate: '6.1%' }))).toBe('$650,000.00 at 6.1%, paid fortnightly');
    expect(detailsSummary(form({ rate: ' 6.1 % ' }))).toBe('$650,000.00 at 6.1%, paid fortnightly');
    expect(detailsSummary(form({ rate: '%' }))).toBe('$650,000.00 at no rate, paid fortnightly');
  });

  it('a balance that does not read counts as none', () => {
    expect(detailsSummary(form({ balance: 'abc' }))).toBe('No balance at 6.10%, paid fortnightly');
    expect(detailsSummary(form({ balance: '' }))).toBe('No balance at 6.10%, paid fortnightly');
  });

  it('Strategy, as the spec words it', () => {
    expect(strategySummary(form())).toBe('Paying $2,100.00 a fortnight, $1,500.00 into the offset each month, 1 lump sum');
    expect(strategySummary(form({ advanced: true }))).toBe('Paying $2,100.00 a fortnight, $1,500.00 into the offset each month, 1 lump sum, debt recycling on');
  });

  it('says nothing about the offset when what goes into it reads as zero', () => {
    expect(strategySummary(form({ offsetMonthly: '0.00' }))).toBe('Paying $2,100.00 a fortnight, 1 lump sum');
    expect(strategySummary(form({ offsetMonthly: '0' }))).toBe('Paying $2,100.00 a fortnight, 1 lump sum');
    expect(strategySummary({ ...formOf({ ...exampleInputs(), offsetMonthlyCents: 0 }) })).toBe('Paying $2,100.00 a fortnight, 1 lump sum');
  });

  it('money that does not read counts as empty', () => {
    expect(strategySummary(form({ repayment: 'abc', offsetMonthly: 'xyz' }))).toBe('Paying the minimum, 1 lump sum');
  });

  it('a negative amount into the offset is said back', () => {
    expect(strategySummary(form({ offsetMonthly: '-150.00' }))).toBe('Paying $2,100.00 a fortnight, −$150.00 into the offset each month, 1 lump sum');
  });
});
