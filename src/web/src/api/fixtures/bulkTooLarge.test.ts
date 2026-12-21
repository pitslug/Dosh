import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';

// As TransactionWriter.RefuseTooLargeToUndo (docs/SPEC.md 4.4, security review 21 December 2026): a bulk action whose undo step
// would hold more than 5,000 rows, counted as the journal counts them, is refused before anything changes.
const TRANSFERS = 2501;

function setup() {
  const importedTransfers = Array.from({ length: TRANSFERS }, (_, i) => ({
    budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', transferAccountId: 'bills', date: '2026-12-02', amountCents: -(i + 1),
  }));
  return createFixtureApi({ signedIn: true, importedTransfers }).forBudget(FIXTURE_BUDGET_ID);
}

const transferIds = async (home: ReturnType<typeof setup>) =>
  (await home.getRegister('everyday', {})).transactions.filter((t) => t.transferAccountId === 'bills' && t.amountCents < 0 && t.amountCents >= -TRANSFERS).map((t) => t.id);

describe('a bulk action too large for one undo step in the fixtures', () => {
  it('refuses a delete of transfers whose other legs make more than 5,000 rows, in the server words, and deletes nothing', async () => {
    const home = setup();
    const ids = await transferIds(home);
    expect(ids).toHaveLength(TRANSFERS);

    const refusal = await home.bulkTransactions({ ids, action: 'delete' }).catch((e: unknown) => e);

    expect(refusal).toBeInstanceOf(ApiError);
    expect(refusal).toMatchObject({ status: 400, code: 'bulk_too_large', message: 'That is too many to delete at once. Delete fewer at a time.' });
    expect(await transferIds(home)).toHaveLength(TRANSFERS);
  });

  it('refuses a clear of them the same way, in its own words, and clears nothing', async () => {
    const home = setup();
    const ids = await transferIds(home);

    const refusal = await home.bulkTransactions({ ids, action: 'clear' }).catch((e: unknown) => e);

    expect(refusal).toMatchObject({ status: 400, code: 'bulk_too_large', message: 'That is too many to change at once. Change fewer at a time.' });
    const rows = (await home.getRegister('everyday', {})).transactions.filter((t) => ids.includes(t.id));
    expect(rows.every((t) => t.state === 'uncleared')).toBe(true);
  });

  it('still makes a delete of as many rows as the largest step holds', async () => {
    const home = setup();
    const ids = (await transferIds(home)).slice(0, 2500);

    const done = await home.bulkTransactions({ ids, action: 'delete' });

    expect(done.changed).toBe(2500);
    expect(done.undoStepId).not.toBeNull();
  });
});
