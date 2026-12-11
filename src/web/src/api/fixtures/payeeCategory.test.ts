import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// The payee's category (SPEC 4.12, "The payee's category") as the fixtures answer it, following PayeeCategory and
// PayeeCategoryTests: the first of the payee's Suggested answers (its used categories, in the order of its choice: most used, the
// default, or last used) that the account takes, for a bank row arriving on the payee, an ingested row and a waiting row a payee
// rule moves to it. No category is stored on a payee.
const RAW = 'INVENTED MART 5434 NOWHERE';
const GROCER = 'Harvest Lane Grocer';
const fed = (date: string, payeeName = RAW, amountCents = -1234) => ({ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date, amountCents, payeeName });
const serve = (rows = [fed('2026-12-07'), fed('2026-12-08')]) => createFixtureApi({ signedIn: true, fedRows: rows });
type Server = ReturnType<typeof serve>;
const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
/** The waiting rows the test's own bank rows made (the seed has waiting rows of its own), found by their dates. */
const waiting = async (api: Server) => (await api.forBudget(FIXTURE_BUDGET_ID).getRegister('everyday', {})).transactions
  .filter((t) => t.needsApproval && ['2026-12-07', '2026-12-08'].includes(t.date) && t.amountCents === -1234);
const grocer = async (api: Server) => must((await api.forBudget(FIXTURE_BUDGET_ID).listAllPayees()).find((p) => p.name === GROCER));
/** A later row for the grocer on Fuel, so its last used category (Fuel) is not its most used one (Groceries). */
const fuelLast = async (api: Server) => {
  await api.forBudget(FIXTURE_BUDGET_ID).createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -500, payeeName: GROCER, categoryId: 'fuel' });
};
const ingestGrocer = async (api: Server, importId: string) => {
  const b = api.forBudget(FIXTURE_BUDGET_ID);
  const answer = await b.ingest('everyday', { source: 'testbank', transactions: [{ importId, date: '2026-12-08', amountCents: -1234, payeeName: GROCER }] });
  return must((await b.getRegister('everyday', {})).transactions.find((t) => t.id === answer.results[0]?.transactionId));
};
/** The server file the words come from, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/Payees/PayeeService.cs`, 'utf8');
}

describe('the payee’s category in the fixtures', () => {
  it('is what a bank row arriving on a known payee takes: its most used category', async () => {
    const api = serve([fed('2026-12-07', GROCER)]);
    const used = must((await api.forBudget(FIXTURE_BUDGET_ID).searchPayees(GROCER))[0]).usedCategories;

    const [row] = await waiting(api);

    expect(must(row).categoryId).toBe(must(used[0]).categoryId);
  });

  it('is what an ingested row takes: the most used category by default, the last used once the payee is set to it', async () => {
    const api = serve([]);
    await fuelLast(api);

    expect((await ingestGrocer(api, 'http:1')).categoryId).toBe('groceries');
    const changed = await api.forBudget(FIXTURE_BUDGET_ID).updatePayee((await grocer(api)).id, { categoryChoice: 'lastUsed' });
    expect(changed.categoryChoice).toBe('lastUsed');
    expect((await ingestGrocer(api, 'http:2')).categoryId).toBe('fuel');
  });

  it('gives a row on a loan nothing: ingested, or moved to the payee by a rule', async () => {
    const onLoan = (date: string) => ({ ...fed(date), accountId: 'mortgage' });
    const api = serve([onLoan('2026-12-07'), onLoan('2026-12-08')]);
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const rows = async () => (await b.getRegister('mortgage', {})).transactions.filter((t) => t.needsApproval && t.amountCents === -1234);
    const [first, second] = await rows();

    await b.updateTransaction(must(first).id, { payeeName: GROCER });

    const moved = must((await rows()).find((t) => t.id === must(second).id));
    expect([moved.payeeName, moved.categoryId, moved.isIncome, moved.needsCategory]).toEqual([GROCER, null, false, false]);
    const answer = await b.ingest('mortgage', { source: 'testbank', transactions: [{ importId: 'http:loan', date: '2026-12-08', amountCents: -55, payeeName: GROCER }] });
    const ingested = must((await b.getRegister('mortgage', {})).transactions.find((t) => t.id === answer.results[0]?.transactionId));
    expect([ingested.payeeName, ingested.categoryId]).toEqual([GROCER, null]);
    // One arriving on the payee by its own name.
    const arrived = serve([{ ...fed('2026-12-07', GROCER), accountId: 'mortgage' }]).forBudget(FIXTURE_BUDGET_ID);
    const row = must((await arrived.getRegister('mortgage', {})).transactions.find((t) => t.needsApproval && t.amountCents === -1234));
    expect([row.payeeName, row.categoryId]).toEqual([GROCER, null]);
  });

  it('gives nothing for a payee with no history', async () => {
    const api = serve([fed('2026-12-07', 'Driftwood Picture Framers')]);

    const [row] = await waiting(api);

    expect(must(row).categoryId).toBeNull();
  });

  it('is given to the other waiting rows a hand-made rule moves, by the payee’s choice', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    await fuelLast(api);
    await b.updatePayee((await grocer(api)).id, { categoryChoice: 'lastUsed' });
    const [first, second] = await waiting(api);

    await b.updateTransaction(must(first).id, { payeeName: GROCER });

    const moved = must((await waiting(api)).find((t) => t.id === must(second).id));
    expect([moved.payeeName, moved.categoryId]).toEqual([GROCER, 'fuel']);
  });

  it('takes the choice as a word, case ignored, and refuses anything else in the server’s words', async () => {
    const api = serve([]);
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const id = (await grocer(api)).id;
    const source = await serverSource();
    expect(source).toContain('"categoryChoice cannot be empty: mostUsed or lastUsed."');
    const refusal = async (body: unknown) => {
      try { await b.updatePayee(id, body as { categoryChoice: 'mostUsed' }); } catch (e) { if (e instanceof ApiError) return [e.status, e.message]; throw e; }
      throw new Error('not refused');
    };
    const unreadable = 'The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes. Field: $.categoryChoice.';

    expect(await refusal({ categoryChoice: 1 })).toEqual([400, unreadable]);
    expect(await refusal({ categoryChoice: 'sometimes' })).toEqual([400, unreadable]);
    expect(await refusal({ categoryChoice: null })).toEqual([400, 'categoryChoice cannot be empty: mostUsed or lastUsed.']);
    expect((await grocer(api)).categoryChoice).toBe('mostUsed');
    expect((await b.updatePayee(id, { categoryChoice: 'LASTUSED' as 'lastUsed' })).categoryChoice).toBe('lastUsed');
  });

  it('a rule made by an edit that creates the payee gives the moved rows the category the edit gave', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const [first, second] = await waiting(api);

    await b.updateTransaction(must(first).id, { payeeName: 'Invented Brand New Shop', categoryId: 'fuel' });

    const moved = must((await b.getRegister('everyday', {})).transactions.find((t) => t.id === must(second).id));
    expect([moved.payeeName, moved.categoryId]).toEqual(['Invented Brand New Shop', 'fuel']);
  });

  it('counts the edit that makes the rule as the payee’s most recent use, so it wins a tie', async () => {
    // Dated before the grocer's history, so only counting the edit as the latest use breaks the tie its way.
    const api = serve([fed('2026-11-01'), fed('2026-11-02')]);
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const rows = (await b.getRegister('everyday', {})).transactions.filter((t) => t.payeeName === RAW);
    const [first, second] = rows;
    // Groceries twice and Household once before; the edit makes it two each.
    await b.updateTransaction(must(first).id, { payeeName: GROCER, categoryId: 'household' });

    const moved = must((await b.getRegister('everyday', {})).transactions.find((t) => t.id === must(second).id));
    expect([moved.payeeName, moved.categoryId]).toEqual([GROCER, 'household']);
  });

  it('is given to waiting rows a rule added in the Payees window moves, and a row with a category keeps it', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    const [first, second] = await waiting(api);
    await b.updateTransaction(must(second).id, { categoryId: 'fuel' });

    await b.addPayeeRule((await grocer(api)).id, 'contains', 'INVENTED MART');

    const rows = await waiting(api);
    expect(rows.map((t) => [t.id, t.payeeName, t.categoryId])).toEqual(expect.arrayContaining([
      [must(first).id, GROCER, 'groceries'],
      [must(second).id, GROCER, 'fuel'],
    ]));
  });
});
