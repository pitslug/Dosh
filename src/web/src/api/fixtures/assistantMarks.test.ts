import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, HOUSEHOLD_ASSISTANT_MARKS, type FixtureOptions } from '.';
import type { AllAccountsRow } from '../types';

// The invented server's side of the AI assistant's changes (docs/SPEC.md 4.42): the marks on rows, the filter and count of
// All accounts, Checked, learning, and the permission on the key, with the server's statuses, codes and words.
const home = (options: FixtureOptions = {}) => createFixtureApi({ signedIn: true, viewer: 'admin', ...options }).forBudget(FIXTURE_BUDGET_ID);
const withMarks = () => home({ assistantMarks: HOUSEHOLD_ASSISTANT_MARKS });
const pw = { proof: { password: 'right' } };
const NEEDS_PAYEES = 'The assistant can categorise and approve only while it reads payees and notes. Include them first.';

async function rowsOf(b: ReturnType<typeof home>, category?: string): Promise<AllAccountsRow[]> {
  return (await b.listAllTransactions({ limit: 5000, ...(category ? { category } : {}) })).transactions;
}
const byPayee = (rows: AllAccountsRow[], payee: string) => {
  const t = rows.find((r) => r.payeeName === payee);
  if (!t) throw new Error(`no row for ${payee}`);
  return t;
};

describe('fixture AI assistant marks (SPEC 4.42)', () => {
  it('has none unless asked for, and the household seed marks one of each kind, in both registers', async () => {
    expect((await rowsOf(home())).every((t) => t.assistantMark === null)).toBe(true);
    expect((await home().listAllTransactions({})).assistantCount).toBe(0);
    const b = withMarks();
    const rows = await rowsOf(b);
    expect(byPayee(rows, 'Pier Fish and Chips').assistantMark).toMatchObject({ what: 'both', on: '2026-12-09' });
    expect(byPayee(rows, 'Coastline Fuel').assistantMark).toMatchObject({ what: 'approved', on: '2026-12-09' });
    expect(byPayee(rows, 'Evergas').assistantMark).toMatchObject({ what: 'categorised', on: '2026-12-09' });
    expect(rows.filter((t) => t.assistantMark).length).toBe(3);
    const register = (await b.getRegister('everyday', {})).transactions;
    expect(register.find((t) => t.payeeName === 'Evergas')?.assistantMark).toEqual(byPayee(rows, 'Evergas').assistantMark);
  });

  it('lists only marked rows under category=assistant, and counts them whatever the filters', async () => {
    const b = withMarks();
    const only = await b.listAllTransactions({ category: 'assistant' });
    expect(only.transactions.map((t) => t.payeeName).sort()).toEqual(['Coastline Fuel', 'Evergas', 'Pier Fish and Chips']);
    expect(only.totalCount).toBe(3);
    expect(only.assistantCount).toBe(3);
    expect((await b.listAllTransactions({ category: 'none' })).assistantCount).toBe(3);
  });

  it('a mark stops showing once a person decides: changes the category, puts the row back, or approves one only categorised', async () => {
    const b = withMarks();
    let rows = await rowsOf(b);
    await b.updateTransaction(byPayee(rows, 'Pier Fish and Chips').id, { categoryId: 'groceries' });
    await b.updateTransaction(byPayee(rows, 'Coastline Fuel').id, { state: 'uncleared' });
    await b.updateTransaction(byPayee(rows, 'Evergas').id, { state: 'cleared' });
    rows = await rowsOf(b);
    expect(rows.filter((t) => t.assistantMark)).toEqual([]);
    expect((await b.listAllTransactions({})).assistantCount).toBe(0);
  });

  it('Checked removes the marks named and says how many; one already gone is no error', async () => {
    const b = withMarks();
    const rows = await rowsOf(b, 'assistant');
    const ids = rows.map((t) => t.assistantMark?.id ?? '');
    expect(await b.assistantChecked({ markIds: [ids[0] ?? '', 'gone'] })).toEqual({ checked: 1 });
    expect((await rowsOf(b, 'assistant')).length).toBe(2);
    expect(await b.assistantChecked({ markIds: ids })).toEqual({ checked: 2 });
    expect((await b.listAllTransactions({})).assistantCount).toBe(0);
    await expect(b.assistantChecked({ markIds: [] })).rejects.toMatchObject({ status: 400 });
  });

  it('learns nothing from a category it gave until that is checked; what it only approved is learned at once', async () => {
    const b = withMarks();
    const used = async (name: string) => (await b.searchPayees(name)).find((p) => p.name === name)?.usedCategories.map((u) => u.categoryId);
    expect(await used('Evergas')).toEqual([]);
    expect(await used('Coastline Fuel')).toContain('fuel');
    expect(await used('Pier Fish and Chips')).not.toContain('eating');
    const evergas = byPayee(await rowsOf(b), 'Evergas');
    await b.assistantChecked({ markIds: [evergas.assistantMark?.id ?? ''] });
    expect(await used('Evergas')).toEqual(['gas']);
    expect(await used('Evergas')).toEqual((await home().searchPayees('Evergas')).find((p) => p.name === 'Evergas')?.usedCategories.map((u) => u.categoryId));
  });
});

describe('fixture AI assistant permission (SPEC 4.42)', () => {
  it('is off, needs payees, and a fresh sign-in to turn on; off needs none; payees off turns it off', async () => {
    const b = home({ assistant: { on: {} } });
    const view = await b.getAssistant();
    expect(view.mayChange).toBe(false);
    const keyId = view.keyId ?? '';
    await expect(b.setAssistantChanges({ keyId, mayChange: true, ...pw })).rejects.toMatchObject({ status: 409, code: 'assistant_needs_payees', message: NEEDS_PAYEES });
    await b.setAssistantPayees({ keyId, includePayees: true, ...pw });
    await expect(b.setAssistantChanges({ keyId, mayChange: true })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect((await b.setAssistantChanges({ keyId, mayChange: true, ...pw })).mayChange).toBe(true);
    expect((await b.setAssistantChanges({ keyId, mayChange: false })).mayChange).toBe(false);
    await b.setAssistantChanges({ keyId, mayChange: true, ...pw });
    expect(await b.setAssistantPayees({ keyId, includePayees: false })).toMatchObject({ includePayees: false, mayChange: false });
    await expect(b.setAssistantChanges({ keyId: 'gone', mayChange: false })).rejects.toMatchObject({ status: 409, code: 'assistant_changed' });
  });

  it('a first key takes mayChange exactly with includePayees, never true without payees; a new key keeps it', async () => {
    const b = home();
    await expect(b.makeAssistantKey({ replaces: null, includePayees: true, ...pw })).rejects.toMatchObject({ status: 400 });
    await expect(b.makeAssistantKey({ replaces: null, includePayees: false, mayChange: true, ...pw })).rejects.toMatchObject({ status: 400 });
    const first = await b.makeAssistantKey({ replaces: null, includePayees: true, mayChange: true, ...pw });
    expect(first.assistant).toMatchObject({ includePayees: true, mayChange: true });
    await expect(b.makeAssistantKey({ replaces: first.assistant.keyId, mayChange: false, ...pw }))
      .rejects.toMatchObject({ status: 400, message: 'mayChange is not taken with replaces: a new key may do what the old one could.' });
    expect((await b.makeAssistantKey({ replaces: first.assistant.keyId, ...pw })).assistant.mayChange).toBe(true);
  });
});
