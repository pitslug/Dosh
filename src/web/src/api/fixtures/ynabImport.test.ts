import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_YNAB_TOKENS as T } from './ynabImport';

// The invented server answers the three import calls with invented data, chosen by an obviously fake token (SPEC 4.11).
const home = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer }).forBudget(FIXTURE_BUDGET_ID);
const firstPlan = async (token: string) => (await home().ynabPlans(token))[0]?.id ?? '';

describe('fixture import from YNAB', () => {
  it('lists invented plans for any well-formed token, and refuses a malformed or refused one with the server’s fixed words', async () => {
    const plans = await home().ynabPlans(T.first);
    expect(plans.length).toBeGreaterThan(1);
    await expect(home().ynabPlans('not a token')).rejects.toMatchObject({ status: 400, message: 'That is not a YNAB personal access token. Paste the token exactly as YNAB shows it.' });
    await expect(home().ynabPlans(T.refused)).rejects.toMatchObject({ status: 400, message: 'YNAB did not accept that token.' });
    await expect(home().ynabPlans(T.unreachable)).rejects.toMatchObject({ status: 502, message: 'YNAB could not be reached.' });
    await expect(home().ynabPlans(T.limit)).rejects.toMatchObject({ status: 503, message: "YNAB's hourly limit has been reached. Try again later." });
  });

  it('refuses a member', async () => {
    await expect(home('member').ynabPlans(T.first)).rejects.toMatchObject({ status: 403, message: 'Only an administrator can import.' });
  });

  it('previews a first import with several kinds of listed item, and a re-run with updates, deletions and rows left alone', async () => {
    const first = await home().ynabPreview({ token: T.first, planId: await firstPlan(T.first) });
    expect(first.firstImport).toBe(true);
    expect(new Set(first.items.map((i) => i.code)).size).toBeGreaterThan(4);
    const rerun = await home().ynabPreview({ token: T.rerun, planId: await firstPlan(T.rerun) });
    expect(rerun.firstImport).toBe(false);
    expect(rerun.counts.transactions).toMatchObject({ updated: expect.any(Number), deleted: expect.any(Number), leftAlone: expect.any(Number) });
    expect(Math.min(rerun.counts.transactions.updated, rerun.counts.transactions.deleted, rerun.counts.transactions.leftAlone)).toBeGreaterThan(0);
  });

  it('stops an export that cannot be imported with import-stopped and a plain reason', async () => {
    await expect(home().ynabPreview({ token: T.stop, planId: await firstPlan(T.stop) })).rejects.toMatchObject({
      status: 409, code: 'import-stopped',
      message: 'The import was stopped: Everyday has a balance of $1,254.50 in YNAB but the export holds none of its transactions, so the export is incomplete. Nothing was imported.',
    });
  });

  it('warns of accounts that do not add up in YNAB, in the server’s shape, and still applies; every other report has none', async () => {
    const api = home();
    const planId = await firstPlan(T.unbalanced);
    const preview = await api.ynabPreview({ token: T.unbalanced, planId });
    expect(preview.unbalanced.map((u) => [u.accountId, u.transactionsCents, u.sourceCents, u.differenceCents, u.hereCents])).toEqual([
      ['fx-acct-home-loan', -41238055, -41329120, -91065, -41238055],
      ['fx-acct-old-ute-loan', 0, -8410, -8410, 0],
    ]);
    expect((await api.ynabApply({ token: T.unbalanced, planId, planHash: preview.planHash })).unbalanced).toHaveLength(2);
    expect((await home().ynabPreview({ token: T.first, planId: await firstPlan(T.first) })).unbalanced).toEqual([]);
    expect((await home().ynabPreview({ token: T.rerun, planId: await firstPlan(T.rerun) })).unbalanced).toEqual([]);
  });

  it('answers the first apply of a drifting plan with plan-changed and a new report, then applies the new hash', async () => {
    const api = home();
    const planId = (await api.ynabPlans(T.changed))[0]?.id ?? '';
    const preview = await api.ynabPreview({ token: T.changed, planId });
    const stale = await api.ynabApply({ token: T.changed, planId, planHash: preview.planHash }).catch((e: unknown) => e);
    expect(stale).toMatchObject({ status: 409, code: 'plan-changed' });
    const fresh = (stale as { problem: { report: { planHash: string } } }).problem.report;
    expect(fresh.planHash).not.toBe(preview.planHash);
    const applied = await api.ynabApply({ token: T.changed, planId, planHash: fresh.planHash });
    expect(applied.applied).toBe(true);
  });

  it('answers the coded refusals: import-busy and try-again on 409, source-unreadable and source-too-large on 502', async () => {
    const planId = await firstPlan(T.first);
    await expect(home().ynabPreview({ token: T.busy, planId })).rejects.toMatchObject({ status: 409, code: 'import-busy' });
    await expect(home().ynabApply({ token: T.clash, planId, planHash: 'any' })).rejects.toMatchObject({ status: 409, code: 'try-again' });
    await expect(home().ynabPlans(T.unreadable)).rejects.toMatchObject({ status: 502, code: 'source-unreadable' });
    await expect(home().ynabPlans(T.tooLarge)).rejects.toMatchObject({ status: 502, code: 'source-too-large' });
    await expect(home().ynabPlans(T.unreachable)).rejects.toMatchObject({ status: 502, code: null });
  });

  it('records the plan a budget was imported from on a successful apply, lists it, and refuses another plan after that', async () => {
    const api = createFixtureApi({ signedIn: true, viewer: 'admin' });
    const budget = api.forBudget(FIXTURE_BUDGET_ID);
    const [ours, other] = await budget.ynabPlans(T.first);
    expect((await api.listBudgets()).find((b) => b.id === FIXTURE_BUDGET_ID)?.importSourceId ?? null).toBeNull();
    const preview = await budget.ynabPreview({ token: T.first, planId: ours?.id ?? '' });
    await budget.ynabApply({ token: T.first, planId: ours?.id ?? '', planHash: preview.planHash });
    expect((await api.listBudgets()).find((b) => b.id === FIXTURE_BUDGET_ID)?.importSourceId).toBe(ours?.id);
    expect((await budget.ynabPreview({ token: T.first, planId: ours?.id ?? '' })).firstImport).toBe(false);
    await expect(budget.ynabPreview({ token: T.first, planId: other?.id ?? '' })).rejects.toMatchObject({ status: 409, code: null });
  });

  it('applies and then gives no answer for the no-answer token, and leaves out the imported plan for the other-account token', async () => {
    const api = createFixtureApi({ signedIn: true, viewer: 'admin' });
    const budget = api.forBudget(FIXTURE_BUDGET_ID);
    const planId = (await budget.ynabPlans(T.noAnswer))[0]?.id ?? '';
    const preview = await budget.ynabPreview({ token: T.noAnswer, planId });
    const lost = await budget.ynabApply({ token: T.noAnswer, planId, planHash: preview.planHash }).catch((e: unknown) => e);
    expect(lost).toBeInstanceOf(TypeError);
    expect((await api.listBudgets()).find((b) => b.id === FIXTURE_BUDGET_ID)?.importSourceId).toBe(planId);
    expect((await budget.ynabPlans(T.otherAccount)).map((p) => p.id)).not.toContain(planId);
  });

  it('gives a different hash when allocations are replaced, and refuses an apply whose option differs from its preview', async () => {
    const api = home();
    const planId = (await api.ynabPlans(T.rerun))[0]?.id ?? '';
    const plain = await api.ynabPreview({ token: T.rerun, planId });
    const replacing = await api.ynabPreview({ token: T.rerun, planId, replaceAllocations: true });
    expect(replacing.planHash).not.toBe(plain.planHash);
    await expect(api.ynabApply({ token: T.rerun, planId, planHash: plain.planHash, replaceAllocations: true })).rejects.toMatchObject({ code: 'plan-changed' });
  });

  it('offers payment categories on a first import, answers with the choices made, and refuses one it did not offer as the server does', async () => {
    const planId = await firstPlan(T.first);
    const plain = await home().ynabPreview({ token: T.first, planId });
    expect(plain.paymentChoices.map((c) => [c.accountId, c.kind, c.categoryId])).toEqual([['fx-acct-car-loan', 'loan', null], ['fx-acct-store-card', 'card', null]]);
    expect(plain.paymentCandidates.map((c) => c.categoryId)).toEqual(['fx-cat-car-repayments', 'fx-cat-rent', 'fx-cat-groceries', 'fx-cat-store-fund']);
    const chosen = await home().ynabPreview({ token: T.first, planId, paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-rent' }] });
    expect(chosen.paymentChoices[0]?.categoryId).toBe('fx-cat-rent');
    expect(chosen.planHash).not.toBe(plain.planHash);

    const refused = { status: 400, code: 'payment-choice-refused', message: "Choose payment categories from the preview's lists. Preview again." };
    for (const paymentCategories of [
      [{ accountId: 'fx-acct-nowhere', categoryId: 'fx-cat-rent' }],
      [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-nowhere' }],
      [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-rent' }, { accountId: 'fx-acct-store-card', categoryId: 'fx-cat-rent' }],
      [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-rent' }, { accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-groceries' }],
    ]) await expect(home().ynabPreview({ token: T.first, planId, paymentCategories })).rejects.toMatchObject(refused);

    const rerun = await home().ynabPreview({ token: T.rerun, planId: await firstPlan(T.rerun) });
    expect([rerun.paymentChoices, rerun.paymentCandidates]).toEqual([[], []]);
    await expect(home().ynabPreview({ token: T.rerun, planId, paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-rent' }] })).rejects.toMatchObject(refused);
  });

  it('accepts a choice already in effect after an Apply as changing nothing, as the server does, and refuses any other', async () => {
    const api = home();
    const planId = await firstPlan(T.first);
    const choice = [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-rent' }];
    const preview = await api.ynabPreview({ token: T.first, planId, paymentCategories: choice });
    await api.ynabApply({ token: T.first, planId, planHash: preview.planHash, paymentCategories: choice });
    const none = await api.ynabPreview({ token: T.first, planId });
    const again = await api.ynabPreview({ token: T.first, planId, paymentCategories: choice });
    expect(again.planHash).toBe(none.planHash);
    expect(again.paymentChoices).toEqual([]);
    await expect(api.ynabPreview({ token: T.first, planId, paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-groceries' }] }))
      .rejects.toMatchObject({ status: 400, code: 'payment-choice-refused' });
  });
});
