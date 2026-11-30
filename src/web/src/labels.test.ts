import { describe, expect, it } from 'vitest';
import { IMPORT_ITEM_GROUPS } from './labels';

// Every reason code the import planner can put on a listed item, copied from src/Api/Import/ImportPlanner.cs (its Item,
// ReportItem, DegradedFrom and DegradeSide calls, and `ShapeCode`, which makes "rule-" + each ShapeRule from
// src/Api/Transactions/TransactionShape.cs). When the planner gains a code, add it here with the group it belongs in.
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
  'left-edited-here': 'Left as they are here',
  'left-reconciled-here': 'Left as they are here',
  'gone-account-closed-here': 'Left as they are here',
  'gone-edited-here': 'Left as they are here',
  'gone-reconciled-here': 'Left as they are here',
  'gone-other-side-not-in-export': 'Left as they are here',
  'skipped-account-closed-here': 'Left as they are here',
  'needed-not-brought': 'Needed to set by hand',
  'possible-bill-or-pay': 'Possible bills and pays',
  'account-closed-in-source': 'Accounts to check',
  'account-kind-differs': 'Accounts to check',
  'account-left-open': 'Accounts to check',
  'account-not-in-export': 'Accounts to check',
  'loan-without-terms': 'Accounts to check',
  'row-account-not-in-export': 'Accounts to check',
  'tracking-activity-not-landed': 'Accounts to check',
  'tracking-valuation-differs': 'Accounts to check',
  'allocation-on-category-with-items': 'Categories and allocations',
  'category-not-created': 'Categories and allocations',
  'unallocated-below-zero': 'Categories and allocations',
  'memo-cut': 'Other things to know',
  'name-cut': 'Other things to know',
  'payee-not-in-export': 'Other things to know',
};
const groupOf = (code: string) => IMPORT_ITEM_GROUPS.find((g) => g.takes(code))?.title;

describe('the import report’s groups', () => {
  it.each(Object.entries(EXPECTED))('files %s under “%s”', (code, title) => expect(groupOf(code)).toBe(title));

  it('files a code it does not know under the last group, so nothing is dropped', () => {
    expect(groupOf('something-new')).toBe('Other things to know');
  });

  it('uses the app’s own words for the groups, never the source’s product terms', () => {
    for (const g of IMPORT_ITEM_GROUPS) expect(g.title).not.toMatch(/target|goal/i);
  });
});
