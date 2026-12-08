import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// The payee's category (SPEC 4.12, "The payee's category") as the fixtures answer it, following PayeeCategory and
// PayeeCategoryTests: the first of the payee's Suggested answers (its used categories, most used first, then its set category)
// that the account takes, for a bank row arriving on the payee and for a waiting row a payee rule moves to it.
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

describe('the payee’s category in the fixtures', () => {
  it('is what a bank row arriving on a known payee takes: its most used category', async () => {
    const api = serve([fed('2026-12-07', GROCER)]);
    const used = must((await api.forBudget(FIXTURE_BUDGET_ID).searchPayees(GROCER))[0]).usedCategories;

    const [row] = await waiting(api);

    expect(must(row).categoryId).toBe(must(used[0]).categoryId);
  });

  it('is what an ingested row on a known payee takes: its most used category over its set one', async () => {
    const api = serve([]);
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    await b.updatePayee((await grocer(api)).id, { lastCategoryId: 'household' });

    const answer = await b.ingest('everyday', { source: 'testbank', transactions: [{ importId: 'http:1', date: '2026-12-08', amountCents: -1234, payeeName: GROCER }] });

    const row = (await b.getRegister('everyday', {})).transactions.find((t) => t.id === answer.results[0]?.transactionId);
    expect(must(row).categoryId).toBe('groceries');
  });

  it('is given to the other waiting rows a hand-made rule moves, its most used category over its set one', async () => {
    const api = serve();
    const b = api.forBudget(FIXTURE_BUDGET_ID);
    // The set category is not the most used one, so only the rule picks Groceries.
    await b.updatePayee((await grocer(api)).id, { lastCategoryId: 'household' });
    const [first, second] = await waiting(api);

    await b.updateTransaction(must(first).id, { payeeName: GROCER });

    const moved = must((await waiting(api)).find((t) => t.id === must(second).id));
    expect([moved.payeeName, moved.categoryId]).toEqual([GROCER, 'groceries']);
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
