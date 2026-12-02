import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { FIXTURE_MONTH } from './seed';
import type { BudgetMonth } from '../types';

const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
const figuresOf = (m: BudgetMonth, id: string) => {
  const c = m.groups.flatMap((g) => g.categories).flatMap((x) => [x, ...x.items]).find((x) => x.id === id);
  if (!c) throw new Error(`missing ${id}`);
  return c.figures;
};
const living = (m: BudgetMonth) => {
  const g = m.groups.find((x) => x.id === 'living');
  if (!g) throw new Error('missing living');
  return g;
};

// Name what is there in the fixtures (SPEC 4.9): the same status, code and words as the server, and the history stays with
// the category's id, which becomes the first line item under a new category of its old name.
describe('Name what is there in the fixtures', () => {
  it('without the field: 409 category_has_history in the server’s words, for an add and a move', async () => {
    const h = home();
    const refusal = { status: 409, code: 'category_has_history', message: 'Groceries already has transactions or allocations, so it cannot hold line items.' };
    await expect(h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fuel card' })).rejects.toMatchObject(refusal);
    await expect(h.updateCategory('fuel', { groupId: 'living', parentId: 'groceries' })).rejects.toMatchObject(refusal);
  });

  it('with the field: the category keeps its id and figures as the first line item; the new parent takes its name and place', async () => {
    const h = home();
    const before = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    const groceries = figuresOf(before, 'groceries');
    const order = living(before).categories.map((c) => c.id);

    const added = await h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fuel card', holdExistingAs: 'Weekly shop' });

    expect(added.parentId).not.toBe('groceries');
    const tree = (await h.listCategories()).find((g) => g.id === 'living');
    const parent = tree?.categories.find((c) => c.id === added.parentId);
    expect(parent?.name).toBe('Groceries');
    expect(parent?.items.map((i) => [i.id, i.name])).toEqual([['groceries', 'Weekly shop'], [added.id, 'Fuel card']]);
    const after = await h.getBudget(FIXTURE_MONTH, 'month', 'now');
    expect(living(after).categories.map((c) => c.id)).toEqual(order.map((id) => (id === 'groceries' ? added.parentId : id)));
    expect(figuresOf(after, 'groceries')).toEqual(groceries);
    expect(living(after).totals).toEqual(living(before).totals);
    expect(after.unallocatedCents).toBe(before.unallocatedCents);
  });

  it('a move with the field puts the moved category beside the held one', async () => {
    const h = home();
    const moved = await h.updateCategory('fuel', { groupId: 'living', parentId: 'groceries', holdExistingAs: 'Weekly shop' });
    const parent = (await h.listCategories()).flatMap((g) => g.categories).find((c) => c.id === moved.parentId);
    expect(parent?.items.map((i) => i.name)).toEqual(['Weekly shop', 'Fuel']);
  });

  it('refuses the field where it cannot apply, and a name in use, in the server’s words', async () => {
    const h = home();
    await expect(h.createCategory({ groupId: 'living', name: 'Loose', holdExistingAs: 'Held' }))
      .rejects.toMatchObject({ status: 400, message: 'holdExistingAs goes with parentId: the category whose history it holds.' });
    const empty = await h.createCategory({ groupId: 'living', name: 'Nothing yet' });
    await expect(h.createCategory({ groupId: 'living', parentId: empty.id, name: 'Inside', holdExistingAs: 'Held' }))
      .rejects.toMatchObject({ status: 400, code: 'category_has_no_history', message: 'Nothing yet has no transactions, allocations or need to hold. Send it without holdExistingAs.' });
    await expect(h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fuel card', holdExistingAs: 'Eating out' }))
      .rejects.toMatchObject({ status: 409, message: 'There is already a category called Eating out (in Living). Names are used once.' });
    await expect(h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fuel card', holdExistingAs: 'fuel card' }))
      .rejects.toMatchObject({ status: 409, message: "Fuel card is the new line item's name too. Names are used once." });
    await expect(h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fuel card', holdExistingAs: ' ' }))
      .rejects.toMatchObject({ status: 400, message: 'A name is required.' });
    await h.updateCategory('groceries', { isHidden: true });
    await expect(h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fuel card', holdExistingAs: 'Weekly shop' }))
      .rejects.toMatchObject({ status: 409, message: 'Groceries is hidden. Show it before naming a line item to hold what is there.' });
  });
});
