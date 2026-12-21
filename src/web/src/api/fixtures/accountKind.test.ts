import { describe, expect, it } from 'vitest';
import { createFixtureApi } from '.';
import { ApiError } from '../api';
import { TRACKING_KIND_FIXED, TRACKING_KIND_FIXED_TEXT } from './index';

/** The server's account service, read from disk (Node's types are not in the client's build). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/Accounts/AccountService.cs`, 'utf8');
}

const refusal = (p: Promise<unknown>) => p.then(() => null, (e: unknown) => (e instanceof ApiError ? [e.status, e.code, e.message] : e));

describe('fixture account kinds (SPEC 4.29)', () => {
  it('copies the tracking refusal’s code and words from the server’s own source', async () => {
    const source = await serverSource();
    expect(source).toContain(`TrackingKindFixedCode = "${TRACKING_KIND_FIXED}";`);
    expect(source).toContain(`TrackingKindFixedText = "${TRACKING_KIND_FIXED_TEXT}";`);
  });

  it('refuses any other kind for a tracking account and changes nothing, as AccountService does', async () => {
    const b = createFixtureApi({ signedIn: true }).forBudget('b-home');
    for (const group of ['cash', 'credit', 'loan'] as const) {
      expect(await refusal(b.updateAccount('super-a', { group }))).toEqual([400, TRACKING_KIND_FIXED, TRACKING_KIND_FIXED_TEXT]);
    }
    const after = (await b.listAccounts()).find((a) => a.id === 'super-a');
    expect(after).toMatchObject({ group: 'tracking', trackingKind: 'super' });
    // Its own kind sent back, with a new tracking kind, is no change of kind.
    expect(await b.updateAccount('super-a', { group: 'tracking', trackingKind: 'investment' })).toMatchObject({ group: 'tracking', trackingKind: 'investment' });
  });
});

describe('fixture owing today (SPEC 4.2, 4.27)', () => {
  it('gives each loan the start’s own balance, leaving a future-dated row out, and nothing on any other kind', async () => {
    const b = createFixtureApi({ signedIn: true }).forBudget('b-home');
    await b.createTransaction({ accountId: 'mortgage', date: '2027-02-01', amountCents: 50000 });
    const accounts = await b.listAccounts();
    const loan = accounts.find((a) => a.id === 'mortgage');
    if (!loan) throw new Error('no mortgage');
    const start = await b.startLoanSimulation('mortgage');

    expect(loan.owingTodayCents).toBe(start.inputs.balanceCents);
    expect(loan.owingTodayCents).toBe(-loan.balanceCents + 50000);
    expect(accounts.filter((a) => a.group !== 'loan').every((a) => a.owingTodayCents === null)).toBe(true);
  });
});
