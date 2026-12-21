import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';
import type { PayeeDetail } from '../types';

// A new budget from another (SPEC 4.43), as the invented server answers it: the server's statuses and words.
const admin = () => createFixtureApi({ signedIn: true, viewer: 'admin' });
const names = (list: { name: string }[]) => list.map((x) => x.name).sort();
/** A payee as the Payees window shows it, without ids or counts. */
const shape = (list: PayeeDetail[]) => list
  .map((p) => `${p.name}|${p.categoryChoice}|${p.otherNames.map((n) => n.name).sort().join(',')}|${p.rules.map((r) => `${r.kind}:${r.text}`).join(',')}`).sort();

describe('fixture: a new budget from another', () => {
  it('copies the categories, needs and pays, and the payees and rules, and answers what it copied', async () => {
    const api = admin();
    const source = api.forBudget(FIXTURE_SECOND_BUDGET_ID);
    const [first] = await source.listAllPayees();
    if (!first) throw new Error('The trial budget has payees.');
    await source.updatePayee(first.id, { categoryChoice: 'lastUsed' });
    await source.addPayeeRule(first.id, 'contains', 'invented shop');
    const sourcePayees = await source.listAllPayees();
    const created = await api.createBudget('Copy', { budgetId: FIXTURE_SECOND_BUDGET_ID, categories: true, payees: true });

    expect(created.name).toBe('Copy');
    expect(created.weekCountWeekday).toBe('thursday');
    const copy = api.forBudget(created.id);
    const tree = await copy.listCategories();
    // The card's payment group holds only its payment category, so it stays behind.
    expect(tree.map((g) => g.name)).toEqual(['Day to day']);
    expect(names(tree.flatMap((g) => g.categories))).toEqual(['Food and drink', 'Gym', 'Gym locker', 'Hobbies', 'Storage unit']);
    const items = await copy.listScheduledItems();
    expect(items.filter((s) => s.kind === 'pay').map((s) => s.name)).toEqual(['Casual work']);
    expect(items.filter((s) => s.kind === 'bill')).toHaveLength(2);
    expect(shape(await copy.listAllPayees())).toEqual(shape(sourcePayees));
    expect(await copy.listAccounts()).toEqual([]);
    expect(created.copied).toEqual({ groups: 1, categories: 5, needs: 4, pays: 1, payees: sourcePayees.length, rules: 1, leftOut: 0 });
    // The source is unchanged.
    expect(names((await source.listCategories()).flatMap((g) => g.categories))).toContain('Store card payment');
  });

  it('copies only what is ticked: payees alone leave the categories and the weekday behind', async () => {
    const api = admin();
    const created = await api.createBudget('Payees only', { budgetId: FIXTURE_BUDGET_ID, categories: false, payees: true });
    expect(created.weekCountWeekday).toBe('friday');
    expect(created.copied?.groups).toBe(0);
    expect(created.copied?.categories).toBe(0);
    const copy = api.forBudget(created.id);
    expect(await copy.listCategories()).toEqual([]);
    expect(shape(await copy.listAllPayees())).toEqual(shape(await api.forBudget(FIXTURE_BUDGET_ID).listAllPayees()));
  });

  it('answers a plain budget with no copied counts when nothing is to start from', async () => {
    const created = await admin().createBudget('Plain');
    expect(created.copied).toBeUndefined();
  });

  it('refuses as the server does: nothing ticked, no source, an unknown source, a name taken, a member', async () => {
    const api = admin();
    await expect(api.createBudget('Nothing', { budgetId: FIXTURE_BUDGET_ID, categories: false, payees: false }))
      .rejects.toMatchObject({ status: 400, message: 'Choose what to keep from the other budget: its categories, its payees or both.' });
    await expect(api.createBudget('No source', { budgetId: '', categories: true, payees: true }))
      .rejects.toMatchObject({ status: 400, message: 'Choose the budget to start from.' });
    await expect(api.createBudget('Unknown', { budgetId: 'b-gone', categories: true, payees: true }))
      .rejects.toMatchObject({ status: 400, message: 'That budget no longer exists.' });
    await expect(api.createBudget('household', { budgetId: FIXTURE_SECOND_BUDGET_ID, categories: true, payees: true }))
      .rejects.toMatchObject({ status: 409, message: 'Another budget already has that name.' });
    expect((await api.listBudgets()).map((b) => b.name)).toEqual(['Household', 'Trying things out']);
    const member = createFixtureApi({ signedIn: true, viewer: 'member' });
    await expect(member.createBudget('Mine', { budgetId: FIXTURE_BUDGET_ID, categories: true, payees: true })).rejects.toMatchObject({ status: 403 });
  });

  it("leaves a loan's repayment behind without counting it: it comes with the loan when the loan is added", async () => {
    const api = admin();
    const source = api.forBudget(FIXTURE_BUDGET_ID);
    const kinds = new Map((await source.listCategories()).flatMap((g) => g.categories.flatMap((c) => [c, ...c.items])).map((c) => [c.id, c.kind]));
    // Give the loan's payment category its repayment, as a loan's terms do.
    const loanPayment = [...kinds].find(([, kind]) => kind === 'loanPayment')?.[0];
    if (!loanPayment) throw new Error('The household has a loan.');
    await source.setNeed(loanPayment, { kind: 'byDate', amountCents: 245000, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2027-01-08', everyMonths: 1 } });
    const bills = (await source.listScheduledItems()).filter((s) => s.kind === 'bill' && s.categoryId !== null);
    const repayments = bills.filter((s) => kinds.get(s.categoryId ?? '') === 'loanPayment');
    expect(repayments.length).toBeGreaterThan(0);
    const created = await api.createBudget('Copy', { budgetId: FIXTURE_BUDGET_ID, categories: true, payees: false });
    const copied = (await api.forBudget(created.id).listScheduledItems()).filter((s) => s.kind === 'bill');
    expect(copied.length + (created.copied?.leftOut ?? 0)).toBe(bills.length - repayments.length);
  });
});
