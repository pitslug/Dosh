import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '.';

// The server's words and list (src/Api/Categories/StarterCategories.cs), copied here and checked against that file on disk
// below, so a change on either side fails.
const REFUSAL = 'This budget already has categories, so the suggested list was not added. Add more in Categories.';
const LIST: [string, string[]][] = [
  ['Bills', ['Rent or mortgage', 'Power', 'Water', 'Phone and internet', 'Insurance', 'Council rates']],
  ['Everyday', ['Groceries', 'Fuel and transport', 'Eating out', 'Household']],
  ['Goals', ['Emergency fund', 'Holiday', 'Christmas and gifts']],
];

/** The server file, read from disk (Node's types are not in the client's build, hence the casts). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/Categories/StarterCategories.cs`, 'utf8');
}

describe('fixture suggested list (SPEC 4.38)', () => {
  it('copies the server’s refusal and list, in order', async () => {
    const source = await serverSource();
    expect(source).toContain(`"${REFUSAL}"`);
    for (const [group, names] of LIST) expect(source).toContain(`("${group}", [${names.map((n) => `"${n}"`).join(', ')}])`);
  });

  it('adds the list to a budget with none, in order, answers the counts, and then refuses with the server’s status, code and words', async () => {
    const server = createFixtureApi({ signedIn: true });
    const b = server.forBudget((await firstBudget(server, 'Fixture starter')).id);
    expect((await b.getBudget('2026-12', 'month', 'now')).gettingStarted?.offersSuggestedList).toBe(true);
    expect(await b.addStarterCategories()).toEqual({ groupCount: 3, categoryCount: 13 });
    const tree = await b.listCategories();
    expect(tree.map((g) => [g.name, g.categories.map((c) => c.name)])).toEqual(LIST);
    expect((await b.getBudget('2026-12', 'month', 'now')).gettingStarted).toMatchObject({ envelopes: true, offersSuggestedList: false });
    const refused = await b.addStarterCategories().then(() => null, (e: unknown) => e);
    expect(refused).toBeInstanceOf(ApiError);
    expect(refused).toMatchObject({ status: 409, message: REFUSAL, code: 'starter_has_categories' });
  });

  it('sends the card only on a new budget that was not imported and has no earlier budget the person can see, as the server does', async () => {
    const server = createFixtureApi({ signedIn: true });
    // The household and the trial budget were made before; the household before the cut-over.
    expect((await server.forBudget(FIXTURE_BUDGET_ID).getBudget('2026-12', 'month', 'now')).gettingStarted).toBeNull();
    expect((await server.forBudget(FIXTURE_SECOND_BUDGET_ID).getBudget('2026-12', 'month', 'now')).gettingStarted).toBeNull();
    const first = await firstBudget(server, 'First');
    const second = await server.createBudget('Second');
    expect((await server.forBudget(first.id).getBudget('2026-12', 'month', 'now')).gettingStarted).toEqual({
      accounts: false, pay: false, envelopes: false, everyDollarHasAJob: false, spending: false, stillNeedsAJobCents: 0, offersSuggestedList: true,
    });
    expect((await server.forBudget(second.id).getBudget('2026-12', 'month', 'now')).gettingStarted).toBeNull();
  });

  it('takes the list on a budget the card is not shown on, once it has no categories of its own: the write ignores how old it is', async () => {
    const server = createFixtureApi({ signedIn: true });
    await firstBudget(server, 'First');
    const second = server.forBudget((await server.createBudget('Second, no card')).id);
    expect((await second.getBudget('2026-12', 'month', 'now')).gettingStarted).toBeNull();
    expect(await second.addStarterCategories()).toEqual({ groupCount: 3, categoryCount: 13 });
  });

  it('refuses the list on the household, which has categories of its own', async () => {
    const b = createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);
    const refused = await b.addStarterCategories().then(() => null, (e: unknown) => e);
    expect(refused).toMatchObject({ status: 409, message: REFUSAL, code: 'starter_has_categories' });
  });
});

/** Deletes every budget the person can see, then makes one: their first. */
async function firstBudget(server: ReturnType<typeof createFixtureApi>, name: string) {
  for (const old of await server.listBudgets()) await server.deleteBudget(old.id, { confirmName: old.name, currentPassword: 'right' });
  return server.createBudget(name);
}
