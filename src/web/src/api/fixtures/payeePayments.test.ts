import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// Payments from the bank (SPEC 4.24) as the fixtures answer them, following PayeePaymentTests and BankPaymentTests.
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/Payees/PayeeService.cs`, 'utf8');
}

const RAW = 'INVENTED CARD PAYMENT';
const fed = (date: string, amountCents = -1234) => ({ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date, amountCents, payeeName: RAW });
const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
const refusal = async (work: Promise<unknown>) => {
  try { await work; } catch (e) { if (e instanceof ApiError) return [e.status, e.message]; throw e; }
  throw new Error('not refused');
};
const serve = (...rows: ReturnType<typeof fed>[]) => createFixtureApi({ signedIn: true, fedRows: rows }).forBudget(FIXTURE_BUDGET_ID);
const named = async (b: ReturnType<typeof serve>) => (await b.getRegister('everyday', {})).transactions.filter((t) => t.payeeName === RAW);

describe('fixture payments from the bank', () => {
  it('copy the server’s words from its own source', async () => {
    const source = await serverSource();
    expect(source).toContain('"Choose an open card or loan."');
    expect(source).toContain('$"{payee.Name} is used for payments, so it cannot be deleted. Merge it into another payee instead."');
  });

  it('take an open card or loan or nothing, and such a payee is never unused', async () => {
    const b = serve();
    const p = must((await b.listAllPayees()).find((x) => x.unused));
    const unused = (await b.listAllPayees()).filter((x) => x.unused).length;
    for (const id of ['everyday', 'no-such-account']) expect(await refusal(b.updatePayee(p.id, { paymentAccountId: id }))).toEqual([400, 'Choose an open card or loan.']);

    expect(await b.updatePayee(p.id, { paymentAccountId: 'card' })).toMatchObject({ paymentAccountId: 'card', unused: false });
    expect(await refusal(b.deletePayee(p.id))).toEqual([409, `${p.name} is used for payments, so it cannot be deleted. Merge it into another payee instead.`]);
    expect(await b.deleteUnusedPayees(unused - 1)).toEqual({ deletedCount: unused - 1 });
    expect(await b.updatePayee(p.id, { paymentAccountId: null })).toMatchObject({ paymentAccountId: null, unused: true });
  });

  it('keep the target’s payment on a merge, or take the source’s', async () => {
    const b = serve();
    const [a, c] = await b.listAllPayees();
    await b.updatePayee(must(a).id, { paymentAccountId: 'card' });
    expect((await b.mergePayee(must(a).id, must(c).id)).paymentAccountId).toBe('card');
    const d = must((await b.listAllPayees()).find((x) => x.id !== must(c).id));
    await b.updatePayee(d.id, { paymentAccountId: 'mortgage' });
    expect((await b.mergePayee(d.id, must(c).id)).paymentAccountId).toBe('card');
  });

  it('learn a payment from an edit of a waiting bank row of a provisional payee, undone and redone with it', async () => {
    const b = serve(fed('2026-12-08'), fed('2026-12-07'));
    const [row] = await named(b);

    const answer = await b.updateTransaction(must(row).id, { transferAccountId: 'card' });

    const card = must((await b.listAccounts()).find((x) => x.id === 'card')).name;
    expect(answer.paymentLearned).toEqual({ payeeName: RAW, accountName: card });
    const pays = async () => must((await b.listAllPayees()).find((x) => x.name === RAW)).paymentAccountId;
    expect(await pays()).toBe('card');
    const step = must(answer.undoStepId);
    await b.undoStep(step);
    expect(await pays()).toBeNull();
    await b.redoStep(step);
    expect(await pays()).toBe('card');
    // A confirmed payee learns nothing by itself.
    await b.updatePayee(must((await b.listAllPayees()).find((x) => x.name === RAW)).id, { paymentAccountId: null });
    expect((await b.updateTransaction(must((await named(b))[0]).id, { transferAccountId: 'card' })).paymentLearned).toBeNull();
    expect((await refusal(b.undoStep(step)))[0]).toBe(409);
  });

  it('learn nothing from money in, or a transfer to a cash account', async () => {
    const b = serve(fed('2026-12-08', 1234), fed('2026-12-07'));
    const cash = must((await b.listAccounts()).find((a) => a.group === 'cash' && a.id !== 'everyday' && !a.isClosed)).id;
    for (const t of await named(b)) {
      expect((await b.updateTransaction(t.id, { transferAccountId: t.amountCents > 0 ? 'card' : cash })).paymentLearned).toBeNull();
    }
  });

  it('bring a fed row in as a payment when its payee is set to be one', async () => {
    const b = serve({ ...fed('2026-12-08'), paymentAccountId: 'card' } as ReturnType<typeof fed>);
    const cash = must((await b.getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'card' && t.date === '2026-12-08'));
    expect(cash).toMatchObject({ amountCents: -1234, needsApproval: true, state: 'uncleared', payeeName: null });
    const other = must((await b.getRegister('card', {})).transactions.find((t) => t.transferAccountId === 'everyday' && t.date === '2026-12-08'));
    expect(other).toMatchObject({ amountCents: 1234, needsApproval: false, state: 'uncleared' });
  });

  it('keep the bank’s own leg as a plain row waiting for approval when an edit drops it, undone with the edit', async () => {
    const b = serve({ ...fed('2026-12-08'), paymentAccountId: 'card' } as ReturnType<typeof fed>,
      { ...fed('2026-12-09', 1234), accountId: 'card', payeeName: 'INVENTED THANK YOU', memo: 'INVENTED NOTE' } as ReturnType<typeof fed>);
    const cash = must((await b.getRegister('everyday', {})).transactions.find((t) => t.transferAccountId === 'card' && t.date === '2026-12-08'));
    const onCard = async () => (await b.getRegister('card', {})).transactions.filter((t) => t.amountCents === 1234);
    const leg = must((await onCard()).find((t) => t.transferAccountId)), bank = must((await onCard()).find((t) => !t.transferAccountId));
    await b.mergeTransactions({ bankId: bank.id, typedId: leg.id });

    const answer = await b.updateTransaction(cash.id, { transferAccountId: null, payeeName: 'Harvest Lane Grocer', categoryId: 'groceries' });

    expect(await onCard()).toEqual([expect.objectContaining({ id: leg.id, transferAccountId: null, categoryId: null, state: 'uncleared', needsApproval: true,
      payeeName: 'INVENTED THANK YOU', memo: 'INVENTED NOTE', proposedMatch: false, matchRole: 'bank' })]);
    await b.undoStep(must(answer.undoStepId));
    expect(await onCard()).toEqual([expect.objectContaining({ id: leg.id, transferAccountId: 'everyday', payeeName: null, proposedMatch: true })]);
  });
});
