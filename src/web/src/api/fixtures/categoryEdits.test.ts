import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';
import { findCategory } from '../../budget/logic';

const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
type Home = ReturnType<typeof home>;
const must = <T,>(v: T | null | undefined): T => { if (v === null || v === undefined) throw new Error('missing'); return v; };
const month = (h: Home) => h.getBudget(FIXTURE_MONTH, 'month', 'now');
const tree = async (h: Home) => (await h.listCategories()).map((g) => ({ id: g.id, ids: g.categories.map((c) => c.id) }));

/** A group of its own with two categories, each allocated in December. */
async function hobbies(h: Home) {
  const g = await h.createCategoryGroup({ name: 'Hobbies' });
  const paint = await h.createCategory({ groupId: g.id, name: 'Paint' });
  const clay = await h.createCategory({ groupId: g.id, name: 'Clay' });
  await h.setAllocation(FIXTURE_MONTH, paint.id, 3000);
  await h.setAllocation(FIXTURE_MONTH, clay.id, 1500);
  return { g, paint, clay };
}

// The invented server answers the category window's and the group panel's writes as the real one does (SPEC 4.6, 4.9).
describe('deleting a group in the fixtures', () => {
  it('deletes an empty group and refuses one holding a category, a payment group and an unknown id in the server\'s words', async () => {
    const h = home();
    const empty = await h.createCategoryGroup({ name: 'Spare shelf' });
    expect(empty.systemKind).toBeNull();
    await h.deleteCategoryGroup(empty.id);
    expect((await tree(h)).some((g) => g.id === empty.id)).toBe(false);
    await expect(h.deleteCategoryGroup('living')).rejects.toMatchObject({ status: 409, message: 'Living still holds categories. Move or delete them first.' });
    await expect(h.deleteCategoryGroup('cards')).rejects.toMatchObject({ status: 409, message: 'Cards is where card payment categories are kept, so it cannot be deleted.' });
    await expect(h.deleteCategoryGroup('debt')).rejects.toMatchObject({ status: 409, message: 'Loans is where loan repayment categories are kept, so it cannot be deleted.' });
    await expect(h.deleteCategoryGroup('nope')).rejects.toMatchObject({ status: 404, message: 'There is no category group with id nope.' });
    expect((await h.listCategories()).find((g) => g.id === 'cards')?.systemKind).toBe('cardPayments');
    expect((await h.listCategories()).find((g) => g.id === 'debt')?.systemKind).toBe('loanPayments');
  });
});

describe('hiding a group in the fixtures', () => {
  it('carries what the hide would return, then clears every shown category out and hides them in one undo step', async () => {
    const h = home();
    const { g, paint, clay } = await hobbies(h);
    const before = await month(h);
    const read = must(before.groups.find((x) => x.id === g.id));
    expect([read.returnOnHideCents, read.laterAllocatedCents, read.hasLaterAllocations]).toEqual([4500, 0, false]);

    const answer = await h.hideCategoryGroup(FIXTURE_MONTH, g.id, 'month', 'now');

    expect([answer.returnedCents, answer.laterCents, answer.hiddenCount]).toEqual([4500, 0, 2]);
    expect(answer.month.unallocatedCents).toBe(before.unallocatedCents + 4500);
    expect([findCategory(answer.month.groups, paint.id)?.isHidden, findCategory(answer.month.groups, clay.id)?.isHidden]).toEqual([true, true]);
    await h.undoStep(must(answer.undoStepId));
    const undone = await month(h);
    expect(findCategory(undone.groups, paint.id)?.figures.allocatedCents).toBe(3000);
    expect(findCategory(undone.groups, paint.id)?.isHidden).toBe(true);
  });

  it('names an overspent category and refuses a group holding the monthly buffer, with the server\'s codes', async () => {
    const h = home();
    await expect(h.hideCategoryGroup(FIXTURE_MONTH, 'living', 'month', 'now'))
      .rejects.toMatchObject({ status: 409, code: 'category_overspent', message: expect.stringMatching(/^Eating out is overspent by \$[\d,.]+\. Cover it first\.$/) });
    const m = await month(h);
    const buffer = must(m.buffer).categoryId;
    const g = must(m.groups.find((x) => x.categories.some((c) => c.id === buffer || c.items.some((i) => i.id === buffer))));
    const name = must(findCategory(m.groups, buffer)).name;
    await expect(h.hideCategoryGroup(FIXTURE_MONTH, g.id, 'month', 'now'))
      .rejects.toMatchObject({ status: 409, code: 'buffer_stays_shown', message: `${g.name} holds ${name}, the monthly buffer. Choose another category as the buffer, or none, before hiding the group.` });
    await expect(h.hideCategoryGroup(FIXTURE_MONTH, 'nope', 'month', 'now')).rejects.toMatchObject({ status: 404, message: 'There is no category group with id nope.' });
  });

  it('names every overspent category when there are several', async () => {
    const h = home();
    const { g, paint, clay } = await hobbies(h);
    await h.setAllocation(FIXTURE_MONTH, paint.id, -100);
    await h.setAllocation(FIXTURE_MONTH, clay.id, -200);
    await expect(h.hideCategoryGroup(FIXTURE_MONTH, g.id, 'month', 'now'))
      .rejects.toMatchObject({ status: 409, code: 'category_overspent', message: 'Paint and Clay are overspent. Cover them first.' });
  });
});

describe('merging a category in the fixtures', () => {
  it('previews the counts, then moves the allocations and deletes the source', async () => {
    const h = home();
    const { g, paint, clay } = await hobbies(h);
    const preview = await h.previewMergeCategory(paint.id, clay.id);
    expect(preview).toMatchObject({ sourceId: paint.id, intoId: clay.id, transactionCount: 0, reconciledCount: 0, allocationMonths: 1, need: 'none' });
    expect((await tree(h)).find((x) => x.id === g.id)?.ids).toEqual([paint.id, clay.id]);

    await h.mergeCategory(paint.id, { intoId: clay.id, expectedTransactions: 0, expectedReconciled: 0 });

    expect((await tree(h)).find((x) => x.id === g.id)?.ids).toEqual([clay.id]);
    expect(findCategory((await month(h)).groups, clay.id)?.figures.allocatedCents).toBe(4500);
  });

  it('refuses in the server\'s order and words', async () => {
    const h = home();
    const { paint, clay } = await hobbies(h);
    await expect(h.mergeCategory(paint.id, { intoId: paint.id })).rejects.toMatchObject({ status: 400, message: 'A category cannot be merged into itself. Choose another category.' });
    await expect(h.previewMergeCategory('nope', clay.id)).rejects.toMatchObject({ status: 404, message: 'There is no category with id nope.' });
    await expect(h.previewMergeCategory(paint.id, 'utilities')).rejects.toMatchObject({ status: 409, message: 'Utilities holds line items. Choose one of its line items instead.' });
    await expect(h.previewMergeCategory('utilities', paint.id)).rejects.toMatchObject({ status: 409, message: 'Utilities holds line items. Merge each of its line items on its own.' });
    await expect(h.previewMergeCategory('cardpay', paint.id)).rejects.toMatchObject({ status: 409, message: expect.stringMatching(/^Credit card payment is the payment category of .+, so it cannot be merged away while the account exists\.$/) });
    await h.hideCategory('2026-12', clay.id);
    await expect(h.previewMergeCategory(paint.id, clay.id)).rejects.toMatchObject({ status: 409, message: 'Clay is hidden. Show it before merging into it.' });
  });

  it('refuses card spending moving into a payment category, counting the rows, and refuses counts that changed with merge_changed', async () => {
    const h = home();
    const { paint, clay } = await hobbies(h);
    const card = must((await h.listAccounts()).find((a) => a.group === 'credit'));
    await h.createTransaction({ accountId: card.id, date: '2026-12-03', amountCents: -500, categoryId: paint.id });
    const payment = must(findCategory((await month(h)).groups, must(card.paymentCategoryId))).name;
    await expect(h.previewMergeCategory(paint.id, must(card.paymentCategoryId))).rejects.toMatchObject({
      status: 409, message: `1 transaction in Paint cannot move to ${payment}: ${payment} is a payment category. Spending on a card must use a normal category.`,
    });
    await expect(h.mergeCategory(paint.id, { intoId: clay.id, expectedTransactions: 0, expectedReconciled: 0 })).rejects.toMatchObject({
      status: 409, code: 'merge_changed', message: 'Paint changed since you were asked: 1 transaction now, none of them reconciled. Nothing was merged; ask again.',
    });
  });
});

describe('moving a category in the fixtures, as the server does', () => {
  it('keeps the place of a move to the place it already has', async () => {
    const h = home();
    const before = must((await tree(h)).find((g) => g.id === 'living')).ids;
    await h.updateCategory('fuel', { groupId: 'living' });
    expect(must((await tree(h)).find((g) => g.id === 'living')).ids).toEqual(before);
  });

  it('stores sortOrder as a number: a move without one goes last, one sent with a move is that number there, a tie broken by name', async () => {
    const h = home();
    await h.updateCategory('fuel', { groupId: 'later' });
    const later = must((await h.listCategories()).find((g) => g.id === 'later')).categories;
    expect(later.at(-1)?.id).toBe('fuel');
    expect(later.at(-1)?.sortOrder).toBe(Math.max(...later.slice(0, -1).map((c) => c.sortOrder)) + 1);
    // Zebra arrives with 0, the number Holiday already has: the two are ordered by name (Holiday first), not by id.
    const zebra = await h.createCategory({ groupId: 'living', name: 'Zebra' });
    expect(zebra.id < 'holiday').toBe(true);
    await h.updateCategory(zebra.id, { groupId: 'later', sortOrder: 0 });
    const after = must((await h.listCategories()).find((g) => g.id === 'later')).categories;
    expect(after.slice(0, 2).map((c) => [c.name, c.sortOrder])).toEqual([['Holiday', 0], ['Zebra', 0]]);
  });

  it('orders by sortOrder, then name with case ignored, then id, and a PATCH of sortOrder sets the number without moving anything else', async () => {
    const h = home();
    const a = await h.createCategoryGroup({ name: 'twin' });
    const b = await h.createCategoryGroup({ name: 'Twin' });
    await h.updateCategoryGroup(a.id, { sortOrder: 90 });
    await h.updateCategoryGroup(b.id, { sortOrder: 90 });
    const twins = (await h.listCategories()).filter((g) => g.sortOrder === 90).map((g) => g.id);
    expect(twins).toEqual([a.id, b.id].sort());
    const living = must((await h.listCategories()).find((g) => g.id === 'living')).categories;
    await h.updateCategory(living[0]?.id ?? '', { sortOrder: 99 });
    const moved = must((await h.listCategories()).find((g) => g.id === 'living')).categories;
    expect(moved.at(-1)?.id).toBe(living[0]?.id);
    expect(moved.slice(0, -1).map((c) => c.sortOrder)).toEqual(living.slice(1).map((c) => c.sortOrder));
  });
});
// Payment groups keep only payment categories (owner, 21 December 2026; CategoryService.RequirePaymentGroupRuleAsync): the
// fixtures refuse with the server's status, code and words, and judge only a change of group.
describe('payment groups in the fixtures', () => {
  it('refuse an ordinary category moved or added into a payment group, and a payment category moved out', async () => {
    const h = home();
    await expect(h.updateCategory('holiday', { groupId: 'cards', parentId: null }))
      .rejects.toMatchObject({ status: 409, code: 'payment_group_payments_only', message: 'Only card and loan payments go in that group.' });
    await expect(h.createCategory({ groupId: 'debt', name: 'Tolls' }))
      .rejects.toMatchObject({ status: 409, code: 'payment_group_payments_only', message: 'Only card and loan payments go in that group.' });
    await expect(h.updateCategory('cardpay', { groupId: 'later', parentId: null }))
      .rejects.toMatchObject({ status: 409, code: 'payment_category_stays', message: 'Card and loan payments stay in their own group.' });
    // A card's payment category never goes to the loans group, nor a loan's to the cards group.
    await expect(h.updateCategory('cardpay', { groupId: 'debt', parentId: null }))
      .rejects.toMatchObject({ status: 409, code: 'payment_category_stays', message: 'Card and loan payments stay in their own group.' });
    await expect(h.updateCategory('homeloan', { groupId: 'cards', parentId: null }))
      .rejects.toMatchObject({ status: 409, code: 'payment_category_stays', message: 'Card and loan payments stay in their own group.' });
    expect((await tree(h)).find((g) => g.id === 'debt')?.ids).toEqual(['homeloan']);
    expect((await tree(h)).find((g) => g.id === 'cards')?.ids).toEqual(['cardpay']);
    expect((await tree(h)).find((g) => g.id === 'later')?.ids).toContain('holiday');
  });

  it('accept a payment category naming the group it is in', async () => {
    const h = home();
    expect((await h.updateCategory('cardpay', { groupId: 'cards', parentId: null })).groupId).toBe('cards');
  });
});
