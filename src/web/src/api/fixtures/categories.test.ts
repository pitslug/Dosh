import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';

const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);

/** The status and words a promise is refused with. */
async function refusal(p: Promise<unknown>): Promise<[number, string]> {
  try {
    await p;
  } catch (e) {
    if (e instanceof ApiError) return [e.status, e.message];
    throw e;
  }
  throw new Error('not refused');
}
const leafIds = async (h: ReturnType<typeof home>, groupId: string) =>
  (await h.listCategories()).find((g) => g.id === groupId)?.categories.map((c) => [c.id, c.items.map((i) => i.id)]);

// The invented server answers the category rules as the real one does: the words are CategoryService's and
// CategoryRules', and the one-name rule's (owner, 2 December 2026).
describe('category names in the fixtures', () => {
  it('refuse a new category whose name a category or line item already has, case ignored, saying where', async () => {
    const h = home();
    expect(await refusal(h.createCategory({ groupId: 'later', name: 'groceries' })))
      .toEqual([409, 'There is already a category called Groceries (in Living). Names are used once.']);
    expect(await refusal(h.createCategory({ groupId: 'later', name: 'ELECTRICITY' })))
      .toEqual([409, 'There is already a category called Electricity (in Bills: Utilities). Names are used once.']);
  });

  it('refuse a rename to a used name, adding that the holder is hidden when it is', async () => {
    const h = home();
    await h.hideCategory('2026-12', 'fuel');
    expect(await refusal(h.updateCategory('holiday', { name: ' fuel ' })))
      .toEqual([409, 'There is already a category called Fuel (in Living). Names are used once. It is hidden.']);
  });

  it('refuse a patch that hides, as the server does, and show a hidden one again', async () => {
    // CategoryService.HideThroughHideWords (owner, 21 December 2026): Hide is the one way to hide.
    const h = home();
    expect(await refusal(h.updateCategory('holiday', { isHidden: true })))
      .toEqual([400, 'A category is hidden with Hide, which gives back the money it holds first. Use Hide on the budget page.']);
    await h.hideCategory('2026-12', 'holiday');
    await h.updateCategory('holiday', { isHidden: false });
    expect((await h.listCategories()).flatMap((g) => g.categories).find((c) => c.id === 'holiday')).toMatchObject({ isHidden: false });
  });

  // The mock-up's hidden Gym, in the second budget so the household's list stays as asserted elsewhere.
  it('start the second budget with a hidden Gym, so the hidden refusal shows without hiding one first', async () => {
    const h = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_SECOND_BUDGET_ID);
    const gym = (await h.listCategories()).flatMap((g) => g.categories).find((c) => c.name === 'Gym');
    expect(gym).toMatchObject({ id: 'tr-gym', isHidden: true });
    expect(await refusal(h.createCategory({ groupId: 'tr-day', name: 'gym' })))
      .toEqual([409, 'There is already a category called Gym (in Day to day). Names are used once. It is hidden.']);
  });

  it('allow a category to change only the case of its own name, and do not count groups', async () => {
    const h = home();
    expect((await h.updateCategory('fuel', { name: 'FUEL' })).name).toBe('FUEL');
    expect((await h.createCategory({ groupId: 'later', name: 'Bills' })).name).toBe('Bills');
    expect((await h.createCategoryGroup({ name: 'Groceries' })).name).toBe('Groceries');
  });
});

describe('moving a category in the fixtures', () => {
  it('makes a category a category in another group', async () => {
    const h = home();
    const moved = await h.updateCategory('fuel', { groupId: 'later', parentId: null });
    expect([moved.groupId, moved.parentId]).toEqual(['later', null]);
    expect((await leafIds(h, 'later'))?.map(([id]) => id)).toContain('fuel');
    expect((await leafIds(h, 'living'))?.map(([id]) => id)).not.toContain('fuel');
  });

  it('makes a line item a category, and its parent with no line items left a category that takes money again', async () => {
    const h = home();
    for (const id of ['power', 'gas', 'water', 'internet']) await h.updateCategory(id, { groupId: 'living', parentId: null });
    const living = await leafIds(h, 'living');
    expect(living?.map(([id]) => id)).toEqual(expect.arrayContaining(['power', 'gas', 'water', 'internet']));
    expect((await leafIds(h, 'bills'))?.find(([id]) => id === 'utilities')).toEqual(['utilities', []]);
    // An empty category with no money may now be allocated to, and may take line items again.
    await h.updateCategory('power', { groupId: 'bills', parentId: 'utilities' });
    expect((await leafIds(h, 'bills'))?.find(([id]) => id === 'utilities')).toEqual(['utilities', ['power']]);
  });

  it('makes a category a line item of an empty category', async () => {
    const h = home();
    const pets = await h.createCategory({ groupId: 'later', name: 'Pets' });
    const moved = await h.updateCategory('holiday', { groupId: 'later', parentId: pets.id });
    expect([moved.groupId, moved.parentId]).toEqual(['later', pets.id]);
    expect((await leafIds(h, 'later'))?.find(([id]) => id === pets.id)).toEqual([pets.id, ['holiday']]);
  });

  it('refuses in the server’s order and words', async () => {
    const h = home();
    const pets = await h.createCategory({ groupId: 'later', name: 'Pets' });
    expect(await refusal(h.updateCategory('fuel', { parentId: 'fuel' }))).toEqual([400, 'A category cannot hold itself.']);
    expect(await refusal(h.updateCategory('cardpay', { groupId: 'later', parentId: pets.id })))
      .toEqual([409, 'Credit card payment is a payment category, so it cannot be a line item.']);
    expect(await refusal(h.updateCategory('utilities', { groupId: 'later', parentId: pets.id })))
      .toEqual([409, 'Utilities holds line items of its own, so it cannot become a line item.']);
    expect(await refusal(h.updateCategory('fuel', { groupId: 'bills', parentId: 'power' })))
      .toEqual([400, 'Electricity is already a line item. Categories nest one level only.']);
    expect(await refusal(h.updateCategory('fuel', { groupId: 'debt', parentId: 'cardpay' })))
      .toEqual([409, 'Credit card payment is a payment category, so it cannot hold line items.']);
    expect(await refusal(h.updateCategory('fuel', { groupId: 'living', parentId: 'groceries' })))
      .toEqual([409, 'Groceries already has transactions or allocations, so it cannot hold line items.']);
    expect(await refusal(h.updateCategory('fuel', { groupId: 'bills', parentId: pets.id })))
      .toEqual([400, 'A line item must be in the same group as the category that holds it.']);
    expect(await refusal(h.updateCategory('fuel', { groupId: 'nowhere', parentId: null })))
      .toEqual([400, 'There is no category group with id nowhere.']);
  });

  it('refuses a category with a Needed amount as a parent, and a new line item under one with money, in the server’s words', async () => {
    const h = home();
    const empty = await h.createCategory({ groupId: 'later', name: 'Pets' });
    await h.setNeed(empty.id, { kind: 'monthly', amountCents: 1000, mode: 'topUp' });
    expect(await refusal(h.updateCategory('fuel', { groupId: 'later', parentId: empty.id })))
      .toEqual([409, 'Pets has a Needed amount. Remove it before adding line items.']);
    expect(await refusal(h.createCategory({ groupId: 'living', parentId: 'groceries', name: 'Fruit' })))
      .toEqual([409, 'Groceries already has transactions or allocations, so it cannot hold line items.']);
  });
});
