import { describe, expect, it } from 'vitest';
import { IMPORT_ITEM_GROUPS, MERGE_TEXT } from './labels';

describe('the merge question', () => {
  it('says a loan repayment takes no one-off, not that it takes no need', () => {
    const words = MERGE_TEXT.ask('Holiday', 'Car loan', '', 0, 'targetTakesNoOneOff');
    expect(words).toContain("Its need is removed: Car loan is a loan's repayment, which repeats, so it takes no need that does not repeat.");
    expect(words).not.toContain('takes no need.');
  });

  it('says a savings category takes only an amount set aside', () => {
    expect(MERGE_TEXT.ask('Groceries', 'Rainy day', '', 0, 'targetIsSavings'))
      .toContain('Its need is removed: Rainy day is savings, which takes only an amount set aside each week, fortnight or month.');
  });
});

// Every reason code the import planner can put on a listed item, copied from src/Api/Import/ImportPlanner.cs (its Item,
// ReportItem, DegradedFrom and DegradeSide calls, and `ShapeCode`, which makes "rule-" + each ShapeRule from
// src/Api/Transactions/TransactionShape.cs). When the planner gains a code, add it here with the group it belongs in.
// The account-payment-category-*, account-kind-unknown and allocation-categories-combined codes were added from the
// importer's rework; category-marked-by-source and category-group-marked-by-source were withdrawn before release and
// must not appear.
const SHAPE_RULES = [
  'AccountNotFound', 'AccountClosed', 'TransferToSameAccount', 'TransferAccountNotFound', 'TransferAccountClosed', 'TransferNotAllowed',
  'SplitTransfer', 'SplitWithCategory', 'SplitIncome', 'SplitLineWithoutCategory', 'CategoryNotFound', 'CategoryHasItems',
  'PaymentCategoryOnCard', 'SplitLineMemoTooLong', 'SplitLineWithoutAmount', 'SplitLinesDoNotAddUp', 'IncomeWithCategory',
  'TransferWithoutEffectCategorised', 'IncomeNotOnCash', 'StartingBalanceShape', 'IngestNotUncleared', 'CategoryRequired', 'ClearedNeedsCategory',
];
const WRITTEN_WITHOUT_CATEGORY = 'Brought across without a category';
const EXPECTED: Record<string, string> = {
  'approved-without-category': WRITTEN_WITHOUT_CATEGORY,
  'split-income-line': WRITTEN_WITHOUT_CATEGORY,
  'split-line-other-side': WRITTEN_WITHOUT_CATEGORY,
  'split-transfer': WRITTEN_WITHOUT_CATEGORY,
  'split-transfer-line': WRITTEN_WITHOUT_CATEGORY,
  'transfer-account-not-in-export': WRITTEN_WITHOUT_CATEGORY,
  'transfer-other-side-missing': WRITTEN_WITHOUT_CATEGORY,
  'transfer-sides-disagree': WRITTEN_WITHOUT_CATEGORY,
  // These rows are written, as plain rows with no category, because of the other side of their transfer.
  'other-side-account-closed-here': WRITTEN_WITHOUT_CATEGORY,
  'other-side-in-another-transfer': WRITTEN_WITHOUT_CATEGORY,
  ...Object.fromEntries(SHAPE_RULES.map((r) => [`rule-${r}`, WRITTEN_WITHOUT_CATEGORY])),
  'left-edited-here': 'Not changed here',
  'left-reconciled-here': 'Not changed here',
  'gone-account-closed-here': 'Not changed here',
  'gone-edited-here': 'Not changed here',
  'gone-reconciled-here': 'Not changed here',
  'gone-other-side-not-in-export': 'Not changed here',
  'skipped-account-closed-here': 'Not changed here',
  'needed-not-brought': 'Needed to set by hand',
  'possible-bill-or-pay': 'Possible needs by a date and pays',
  'account-closed-in-source': 'Accounts to check',
  'account-kind-differs': 'Accounts to check',
  'account-left-open': 'Accounts to check',
  'account-not-in-export': 'Accounts to check',
  'loan-without-terms': 'Accounts to check',
  'row-account-not-in-export': 'Accounts to check',
  'tracking-activity-not-landed': 'Accounts to check',
  'tracking-valuation-differs': 'Accounts to check',
  // Added from the importer's rework: pairing each card's payment category, and an account kind the importer does not know.
  'account-payment-category-matched': 'Accounts to check',
  'account-payment-category-unmatched': 'Accounts to check',
  'account-payment-category-without-account': 'Accounts to check',
  'account-payment-category-open-one-taken': 'Accounts to check',
  'account-kind-unknown': 'Accounts to check',
  // Added from the importer's rework: several source categories brought into one here, their allocations added together.
  'allocation-categories-combined': 'Categories and allocations',
  'allocation-on-category-with-items': 'Categories and allocations',
  'category-not-created': 'Categories and allocations',
  'unallocated-below-zero': 'Categories and allocations',
  'category-treated-as-uncategorised': 'Categories and allocations',
  'category-group-gone': 'Categories and allocations',
  // A target on a category the owner chose as a card's or loan's payment category: for a loan, the action is entering its terms.
  'needed-on-payment-category': 'Accounts to check',
  'memo-cut': 'Other things to know',
  'name-cut': 'Other things to know',
  'payee-not-in-export': 'Other things to know',
};
const groupOf = (code: string) => IMPORT_ITEM_GROUPS.find((g) => g.takes(code))?.title;

describe('the import report’s groups', () => {
  it.each(Object.entries(EXPECTED))('files %s under “%s”', (code, title) => expect(groupOf(code)).toBe(title));

  it('lists no withdrawn code', () => {
    for (const withdrawn of ['category-marked-by-source', 'category-group-marked-by-source']) expect(Object.keys(EXPECTED)).not.toContain(withdrawn);
  });

  it('files a code it does not know under the last group, so nothing is dropped', () => {
    expect(groupOf('something-new')).toBe('Other things to know');
  });

  it('uses the app’s own words for the groups, never the source’s product terms', () => {
    for (const g of IMPORT_ITEM_GROUPS) expect(g.title).not.toMatch(/target|goal/i);
  });
});
