import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// Payee rules (SPEC 4.12, "Payee rules") as the fixtures answer them, following PayeeRuleAutomaticTests and PayeeRuleWindowTests:
// the rule a hand edit of a waiting bank row's payee makes, undone and redone with the edit, and the Payees window's endpoints.
const RULE_EXISTS = 'Another rule already uses this text.';
const UNREADABLE = 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.';

/** The server files the words come from, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return ['Payees/PayeeService.cs', 'Logging/RequestLog.cs', 'Transactions/TransactionWriter.cs'].map((f) => fs.readFileSync(`${cwd}/../Api/${f}`, 'utf8')).join(' ');
}

const RAW = 'INVENTED MART 5434 NOWHERE';
const fed = (date: string, payeeName = RAW) => ({ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date, amountCents: -1234, payeeName });
const serve = (rows = [fed('2026-12-07'), fed('2026-12-08')]) => createFixtureApi({ signedIn: true, fedRows: rows });
type Server = ReturnType<typeof serve>;
const rowsNamed = async (api: Server, name: string) =>
  (await api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions.filter((t) => t.payeeName === name);
const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
const listed = async (api: Server, name: string) => must((await api.forBudget(FIXTURE_BUDGET_ID).listAllPayees()).find((p) => p.name === name));
const refusal = async (work: Promise<unknown>) => {
  try { await work; } catch (e) { if (e instanceof ApiError) return { status: e.status, code: e.code, message: e.message }; throw e; }
  throw new Error('not refused');
};

describe('fixture payee rules', () => {
  it('copy the server’s words and codes from its own source', async () => {
    const source = await serverSource();
    expect(source).toContain(`"${RULE_EXISTS}"`);
    expect(source).toContain(`"${UNREADABLE}"`);
    expect(source).toContain('"payee_rule_exists"');
    expect(source).toContain('"kind is required: equals or contains."');
    expect(source).toContain('"kind cannot be empty: equals or contains."');
    expect(source).toContain('"text cannot be empty."');
    expect(source).toContain('"payeeId cannot be empty."');
    expect(source).toContain('$"{payee.Name} is used by transactions or rules, so it cannot be deleted. Merge it into another payee instead."');
    expect(source).toContain('$"{payee.Name} is used by transactions, so it cannot be deleted. Merge it into another payee instead."');
    expect(source).toContain('$"There is no payee rule with id {id}."');
  });

  it('make the rule when a waiting bank row’s payee changes from a provisional one, and move its other waiting rows', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const [first] = await rowsNamed(api, RAW);

    const answer = await b.updateTransaction(must(first).id, { payeeName: 'Invented Mart' });

    expect(answer.ruleMade).toEqual({ kind: 'equals', text: RAW, payeeName: 'Invented Mart', moved: 1 });
    expect(await rowsNamed(api, RAW)).toHaveLength(0);
    expect(await rowsNamed(api, 'Invented Mart')).toHaveLength(2);
    expect((await listed(api, 'Invented Mart')).rules).toEqual([{ id: expect.any(String), kind: 'equals', text: RAW }]);
  });

  it('make no rule from an edit that leaves the payee alone, and none for a row that is not waiting', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const [first, second] = await rowsNamed(api, RAW);
    expect((await b.updateTransaction(must(first).id, { memo: 'changed' })).ruleMade).toBeNull();
    await b.updateTransaction(must(second).id, { categoryId: 'groceries', approveIfReady: true });
    expect((await b.updateTransaction(must(second).id, { payeeName: 'Invented Mart' })).ruleMade).toBeNull();
    expect((await listed(api, 'Invented Mart')).rules).toEqual([]);
  });

  it('undo the rule with the rows, and redo it', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const [first] = await rowsNamed(api, RAW);
    const step = must((await b.updateTransaction(must(first).id, { payeeName: 'Invented Mart' })).undoStepId);

    await b.undoStep(step);
    expect(await rowsNamed(api, RAW)).toHaveLength(2);
    expect((await listed(api, 'Invented Mart')).rules).toEqual([]);

    await b.redoStep(step);
    expect(await rowsNamed(api, 'Invented Mart')).toHaveLength(2);
    expect((await listed(api, 'Invented Mart')).rules.map((r) => r.text)).toEqual([RAW]);
  });

  it('add a rule, applying the rules to waiting rows of provisional payees, and refuse its kind and text twice', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const grocer = await listed(api, 'Harvest Lane Grocer');

    const answer = await b.addPayeeRule(grocer.id, 'contains', '  invented   mart ');

    expect(answer.applied).toBe(2);
    expect(answer.payee.rules).toEqual([{ id: expect.any(String), kind: 'contains', text: 'invented mart' }]);
    expect(await rowsNamed(api, RAW)).toHaveLength(0);
    expect(await refusal(b.addPayeeRule(grocer.id, 'contains', 'INVENTED MART'))).toEqual({ status: 409, code: 'payee_rule_exists', message: RULE_EXISTS });
    expect(await refusal(b.addPayeeRule(grocer.id, 'equals', ' '))).toMatchObject({ status: 400, message: 'text cannot be empty.' });
  });

  it('change and remove a rule; removing moves nothing and a rule’s payee is not unused', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const grocer = await listed(api, 'Harvest Lane Grocer');
    const rule = must((await b.addPayeeRule(grocer.id, 'equals', 'Nothing Like It')).payee.rules[0]);

    expect((await b.updatePayeeRule(rule.id, { kind: 'contains', text: 'Invented Mart' })).applied).toBe(2);
    await b.deletePayeeRule(rule.id);
    expect(await rowsNamed(api, RAW)).toHaveLength(0);
    expect((await listed(api, 'Harvest Lane Grocer')).rules).toEqual([]);
    expect(await refusal(b.deletePayeeRule(rule.id))).toMatchObject({ status: 404, message: `There is no payee rule with id ${rule.id}.` });

    const unused = must((await b.listAllPayees()).find((p) => p.unused));
    await b.addPayeeRule(unused.id, 'equals', 'Some Bank Name');
    expect((await listed(api, unused.name)).unused).toBe(false);
    expect(await refusal(b.deletePayee(unused.id))).toMatchObject({
      status: 409, message: `${unused.name} is used by transactions or rules, so it cannot be deleted. Merge it into another payee instead.`,
    });
  });

  it('leave waiting rows on a closed account where they are, for the automatic rule and for a rule added', async () => {
    const closedRow = { ...fed('2026-12-06'), accountId: 'oldsave' };
    const api = serve([fed('2026-12-07'), fed('2026-12-08'), closedRow]);
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const onClosed = async () => (await b.getRegister('oldsave', {})).transactions.find((t) => t.date === closedRow.date);
    const [first] = await rowsNamed(api, RAW);

    expect((await b.updateTransaction(must(first).id, { payeeName: 'Invented Mart' })).ruleMade?.moved).toBe(1);
    expect((await onClosed())?.payeeName).toBe(RAW);

    const grocer = await listed(api, 'Harvest Lane Grocer');
    expect((await b.addPayeeRule(grocer.id, 'contains', 'INVENTED')).applied).toBe(0);
    expect((await onClosed())?.payeeName).toBe(RAW);
  });
});
