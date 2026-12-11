import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// A loan's rates (docs/SPEC.md 4.25) in the fixtures, as the server's AccountService keeps them.
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
const read = (list: { fromDate: string; rateBasisPoints: number }[]) => list.map((r) => [r.fromDate, r.rateBasisPoints]);
const refusal = (p: Promise<unknown>) => p.then(() => { throw new Error('not refused'); }, (e: { status: number; message: string }) => [e.status, e.message]);
const rateOf = async (b: ReturnType<typeof home>, id = 'mortgage') => (await b.listAccounts()).find((a) => a.id === id)?.loan?.rateBasisPoints;
/** The item, failing the test when it is missing. */
function must<T>(v: T | null | undefined): T {
  if (v === undefined || v === null) throw new Error('missing');
  return v;
}

const NOT_LOAN = 'Only a loan account has rates.';
const BOUNDS = 'A loan rate must be between 0% and 100%.';
const LAST = 'A loan keeps at least one rate.';
const NO_RATE = 'There is no such rate on this loan.';

describe('fixture loan rates', () => {
  it('copies the server\'s words', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const source = ['AccountService.cs', 'LoanTerms.cs'].map((f) => fs.readFileSync(`${cwd}/../Api/Accounts/${f}`, 'utf8')).join(' ');
    for (const words of [NOT_LOAN, BOUNDS, LAST, NO_RATE]) expect(source, words).toContain(`"${words}"`);
  });

  it('adds, replaces and removes, today\'s rate following', async () => {
    const b = home();
    const start = [['2024-03-01', 625], ['2025-03-01', 600], ['2025-06-01', 575], ['2026-10-01', 550]];
    expect(read(await b.listLoanRates('mortgage'))).toEqual(start);
    expect(read(await b.addLoanRate('mortgage', { fromDate: '2027-01-01', rateBasisPoints: 500 }))).toEqual([...start, ['2027-01-01', 500]]);
    expect(await rateOf(b)).toBe(550);
    const list = await b.addLoanRate('mortgage', { fromDate: '2026-10-01', rateBasisPoints: 540 });
    expect(list).toHaveLength(5);
    expect(await rateOf(b)).toBe(540);
    await b.removeLoanRate('mortgage', must(list[3]).id);
    expect(await rateOf(b)).toBe(575);
  });

  it('follows a change of terms, and a new loan starts with its own', async () => {
    const b = home();
    await b.updateAccount('mortgage', { loan: { rateBasisPoints: 524, repaymentCents: 320000, frequency: 'monthly', offsetAccountId: null }, rateFrom: '2026-12-01' });
    expect(read(await b.listLoanRates('mortgage')).at(-1)).toEqual(['2026-12-01', 524]);
    const made = await b.createAccount({ name: 'Car loan', group: 'loan', openingCents: -100, asAt: '2026-11-05',
      loan: { rateBasisPoints: 700, repaymentCents: 100, frequency: 'weekly', nextDue: '2026-12-21', offsetAccountId: null } });
    expect(read(await b.listLoanRates(made.id))).toEqual([['2026-11-05', 700]]);
    expect(await refusal(b.removeLoanRate(made.id, must((await b.listLoanRates(made.id))[0]).id))).toEqual([409, LAST]);
  });

  it('refuses as the server does', async () => {
    const b = home();
    expect(await refusal(b.listLoanRates('everyday'))).toEqual([400, NOT_LOAN]);
    expect(await refusal(b.addLoanRate('mortgage', { fromDate: '2026-12-01', rateBasisPoints: 10001 }))).toEqual([400, BOUNDS]);
    expect(await refusal(b.addLoanRate('mortgage', { fromDate: '1899-12-31', rateBasisPoints: 1 }))).toEqual([400, 'fromDate must be between 1900-01-01 and 2999-12-31.']);
    expect(await refusal(b.removeLoanRate('mortgage', 'nope'))).toEqual([404, NO_RATE]);
    const terms = { rateBasisPoints: 10001, repaymentCents: 1, frequency: 'weekly' as const, nextDue: '2026-12-21', offsetAccountId: null };
    expect(await refusal(b.updateAccount('mortgage', { loan: terms }))).toEqual([400, BOUNDS]);
    expect(await refusal(b.createAccount({ name: 'Bad', group: 'loan', openingCents: 0, asAt: '2026-12-01', loan: terms }))).toEqual([400, BOUNDS]);
    expect((await b.listAccounts()).some((a) => a.name === 'Bad')).toBe(false);
  });

  it('keeps the rate when an edit of the terms leaves it out', async () => {
    const b = home();
    await b.updateAccount('mortgage', { loan: { repaymentCents: 1, frequency: 'weekly', offsetAccountId: null } });
    expect(await rateOf(b)).toBe(550);
    expect(await b.listLoanRates('mortgage')).toHaveLength(4);
  });
});
