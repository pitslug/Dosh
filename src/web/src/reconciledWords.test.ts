import { describe, expect, it } from 'vitest';
import { RECONCILED_TEXT } from './labels';
import { createFixtureApi, FIXTURE_BUDGET_ID } from './api/fixtures';

// The questions a reconciled row's Delete and Mark not cleared ask (owner, 8 December 2026; SPEC 4.4) are the server's own words
// (ReconciledLock.DeleteWords and UnclearWords), read from its source here, and the fixtures refuse in the same words and code.
async function lockSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/Transactions/ReconciledLock.cs`, 'utf8');
}

describe('the reconciled row questions’ words', () => {
  it('are the server’s', async () => {
    const source = await lockSource();
    expect(source).toContain('$"{Who(payeeName)} is reconciled. Deleting it unlocks it, and the account will need reconciling again."');
    expect(source).toContain('$"{Who(payeeName)} is reconciled. Marking it not cleared unlocks it, and the account will need reconciling again."');
    expect(source).toContain('"This transaction"');
    expect(RECONCILED_TEXT.delete('Shop')).toBe('Shop is reconciled. Deleting it unlocks it, and the account will need reconciling again.');
    expect(RECONCILED_TEXT.unclear(null)).toBe('This transaction is reconciled. Marking it not cleared unlocks it, and the account will need reconciling again.');
  });

  it('are the fixtures’ refusals, and the unlock beside the action does it in one write', async () => {
    const api = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
    const row = (await api.getRegister('everyday', {})).transactions.find((t) => t.state === 'reconciled' && t.payeeName === 'Harvest Lane Grocer');
    if (!row) throw new Error('missing');
    await expect(api.deleteTransaction(row.id)).rejects.toMatchObject({ status: 409, code: 'reconciled_locked', message: RECONCILED_TEXT.delete('Harvest Lane Grocer') });
    await expect(api.updateTransaction(row.id, { state: 'uncleared' })).rejects.toMatchObject({ status: 409, code: 'reconciled_locked', message: RECONCILED_TEXT.unclear('Harvest Lane Grocer') });
    const unclear = await api.updateTransaction(row.id, { unlock: true, state: 'uncleared' });
    expect(unclear.state).toBe('uncleared');
    const again = (await api.getRegister('everyday', {})).transactions.find((t) => t.state === 'reconciled' && t.id !== row.id);
    if (!again) throw new Error('missing');
    await api.deleteTransaction(again.id, true);
    expect((await api.getRegister('everyday', {})).transactions.some((t) => t.id === again.id)).toBe(false);
  });
});
