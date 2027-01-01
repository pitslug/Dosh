// Every user-facing term the app uses for its own concepts lives here, so a
// name can change in one place (brief 9.1). The app's display name is not here:
// it comes from GET /api/auth/config.
import type { BufferNotInEffect } from './api/types';

export const L = {
  unallocated: 'Unallocated',
  needed: 'Needed',
  allocated: 'Allocated',
  spent: 'Spent',
  available: 'Available',
  underfunded: 'Underfunded',
  fundedAhead: 'Funded ahead',
  daysOfCash: 'Days of cash',
  fundedFor: 'Funded for',
  nextPay: 'Next pay',
  categories: 'Categories',
  category: 'Category',
  uncategorised: 'Uncategorised',
  pay: 'Pay',
  /** The Budget settings section, and its budget menu item, that holds the pays. One entry is still a pay. */
  income: 'Income',
  payees: 'Payees',
  lineItem: 'Line item',
  group: 'Group',

  budget: 'Budget',
  accounts: 'Accounts',
  loanSimulator: 'Loan simulator',
  reports: 'Reports',
  allAccounts: 'All accounts',
  /** At the side panel's foot: the running version, from the server (SPEC 4.16). */
  version: (v: string) => `Version ${v}`,
  /** Under it, the side panel's last line: the link to the project's own page for reports (SPEC 4.16, owner 25 December 2026). */
  report: 'Report a problem or idea',
  /** The box above it while a newer release exists (SPEC 4.36, owner 18 December 2026): the words before the version, in bold. */
  newVersion: 'New version available: ',
  whatsNew: "What's new",
  install: 'Install',
  tryAgain: 'Try again',
  viewOnly: 'View only',
  /** Under the budget's name while `GET /budgets` cannot be read (SPEC 4.39), beside Try again. */
  budgetsUnread: 'Your budgets could not be read, so nothing can be changed here.',
  didNotInstall: (v: string) => `${v} did not install`,
  /** In the tab that opens on the new version. */
  nowVersion: (app: string, v: string) => `${app} is now ${v}`,
  /** The installing screen (SPEC 4.36): its heading, what becomes of this tab, the line under it and the note after three minutes. */
  updatingTo: (v: string) => `Updating to ${v}`,
  opensInNewTab: (app: string) => `${app} will open in a new tab. You can close this one.`,
  openedInNewTab: (app: string) => `${app} is open in a new tab. You can close this one.`,
  budgetCopied: 'Your budget is copied before the new version opens it.',
  /** Check for updates beside the version (SPEC 4.36, owner 19 December 2026): its name, and what it says beside it. */
  checkForUpdates: 'Check for updates',
  checking: 'Checking…',
  upToDate: 'Up to date',
  checkFailed: 'Could not check for updates. Try again later.',
  /** While the Windows tray downloads what a check found, and when that download fails (owner, 19 December 2026). */
  downloading: 'Update found. Downloading…',
  downloadFailed: 'Could not download the update. Try again later.',
  updateSlow: (app: string) => `If ${app} has not opened, open it from the Start menu.`,
  settings: 'Settings',
  budgetSettings: 'Budget settings',
  gettingStarted: 'Getting started',
  newBudget: 'New budget',
  phoneVersion: 'Phone version',
  /** Settings' switch between the phone version and the website (owner, 22 December 2026). */
  thisDevice: 'This device',
  deviceApp: 'App',
  deviceWeb: 'Web',
  staysOnWeb: 'This browser stays on the website.',
  setUpPay: 'Set up pay',
  signOut: 'Sign out',

  now: 'Now',
  plan: 'Plan',
  /** The greyed Now, Plan switch's title on the Runway and the Board (owner, 21 December 2026). */
  planOnList: 'Plan is on the List',
  actual: 'actual',
  averaged: 'averaged',

  cleared: 'Cleared',
  toApprove: 'To approve',
  notCleared: 'Not cleared',
  balance: 'Balance',
  runningTotal: 'Running total',
  reconcile: 'Reconcile',
  transfer: 'Transfer',
  /** A lone transfer leg's Payee words (owner, 5 December 2026): "Transfer to Savings (other side missing)". */
  otherSideMissing: (words: string) => `${words} (other side missing)`,
  /** Money between cash and a card or a loan (owner, 1 December 2026). */
  payment: 'Payment',
  split: 'Split',
  startingBalance: 'Starting balance',
} as const;

/** The budget page's layouts (brief 9.2), in the order the switch shows them. */
export const LAYOUT_LABEL = { list: 'List', runway: 'Runway', board: 'Board' } as const;

/** The Board's strip of pays and bills coming up (the window is the server's). */
export const COMING_UP_TITLE = 'Coming up in the next three weeks';
/** The strip's mark on a need's date that what has been assigned towards it covers (SPEC 4.15). */
export const COVERED_MARK = 'Covered';


/** The Runway's pay row, its column flag, and its legend. */
export const RUNWAY_TEXT = {
  payRow: 'Pay coming in',
  moneyThere: 'Money is there',
  notFunded: 'Not funded yet',
  billFalls: 'Falls due here',
  billNotCovered: 'Due, not covered',
  fundedLine: 'Funded-ahead line',
} as const;
export const payFlagText = (names: string[]): string => `${L.pay}: ${names.join(', ')}`;

export const STATUS_TEXT = { covered: 'Covered', short: 'Short this month', overspent: 'Overspent' } as const;

/** Snoozing a need for a month (owner, 1 January 2027; SPEC 4.47). */
export const SNOOZE_TEXT = {
  snooze: 'Snooze',
  unsnooze: 'Unsnooze',
  menu: (month: string) => `Snooze for ${month}`,
  status: (month: string) => `Snoozed for ${month}`,
  snoozed: (name: string, month: string) => `${name} is snoozed for ${month}`,
  unsnoozed: (name: string) => `${name} is no longer snoozed`,
  onWay: (name: string) => `The last change to ${name} is still being saved.`,
} as const;

/** The side panel's dot: an account's transactions waiting for approval or a category (the server's attentionCount). */
export const attentionText = (count: number): string => `${count} transaction${count === 1 ? '' : 's'} to approve or categorise`;
/** The same dot on a collapsed group heading, which says no number: the client adds up no counts. */
export const GROUP_ATTENTION_TEXT = 'Holds transactions to approve or categorise';

/**
 * The questions a reconciled row's Delete and Mark not cleared ask in the bar above the list (owner, 8 December 2026; SPEC 4.4):
 * the server's own words (`ReconciledLock.DeleteWords`, `UnclearWords`), pinned by `reconciledWords.test.ts`. `who` is the
 * row's payee, or none.
 */
export const RECONCILED_TEXT = {
  deleteTitle: 'Unlock and delete?',
  deleteYes: 'Unlock and delete',
  unclearTitle: 'Unlock and mark not cleared?',
  unclearYes: 'Unlock and mark not cleared',
  saveTitle: 'Unlock and save?',
  saveYes: 'Unlock and save',
  delete: (who: string | null | undefined) => `${who || 'This transaction'} is reconciled. The account will need reconciling again.`,
  unclear: (who: string | null | undefined) => `${who || 'This transaction'} is reconciled. The account will need reconciling again.`,
  /** A row menu choice that cannot unlock several rows at once. */
  severalLocked: 'Reconciled. Unlock them one at a time.',
} as const;

/** What a row's state symbol says (SPEC 4.20); `toApprove` is a row waiting for approval. */
export const STATE_TEXT = {
  uncleared: 'Not cleared',
  toApprove: 'To approve',
  cleared: 'Cleared',
  reconciled: 'Reconciled',
} as const;

/** The register's legend, on both registers (SPEC 4.20). */
export const LEGEND_TEXT = {
  uncleared: 'Not cleared',
  toApprove: 'To approve (bold)',
  cleared: 'Cleared',
  reconciled: 'Reconciled',
} as const;

export const ACCOUNT_GROUP_LABEL = {
  cash: 'Cash',
  credit: 'Credit cards',
  loan: 'Loans',
  tracking: 'Tracking',
  closed: 'Closed',
} as const;

export const ACCOUNT_KIND_TEXT = {
  cash: 'Cash account',
  credit: 'Credit card',
  loan: 'Loan',
  tracking: 'Tracking account',
} as const;

/** Options in the "Kind of account" list, in the two sections the mock-up shows. */
export const ACCOUNT_KIND_OPTIONS = [
  { value: 'cash', label: 'Everyday, savings or offset', section: 'In the budget' },
  { value: 'credit', label: 'Credit card', section: 'In the budget' },
  { value: 'loan', label: 'Home loan or personal loan', section: 'In the budget' },
  { value: 'property', label: 'Property', section: 'Tracking only' },
  { value: 'super', label: 'Super', section: 'Tracking only' },
  { value: 'investment', label: 'Shares or investments', section: 'Tracking only' },
  { value: 'other', label: 'Other', section: 'Tracking only' },
] as const;

export const LOAN_FREQUENCY_LABEL = { weekly: 'Weekly', fortnightly: 'Fortnightly', monthly: 'Monthly' } as const;

/**
 * Undo and redo (SPEC 4.14): the buttons, their titles, the toast, and the words for each step. A step's words are built
 * from what was on screen and the server's counts; the client works out no figure for them.
 */
export const UNDO_TEXT = {
  undo: 'Undo',
  redo: 'Redo',
  nothingTo: (direction: 'undo' | 'redo') => `Nothing to ${direction}`,
  rowOpen: 'Save or cancel the row first',
  answerFirst: 'Answer the question above the list first',
  amountOpen: 'Finish the amount first',
  done: (direction: 'undo' | 'redo', label: string) => `${direction === 'undo' ? 'Undone' : 'Redone'}: ${label}`,
  keyLegend: 'undo',

  /** "Woolworths, $45.20", or "a transfer to Savings, $200.00". */
  about: (who: string, money: string) => `${who}, ${money}`,
  aTransaction: 'a transaction',
  anotherAccount: 'another account',
  aTransfer: (to: boolean, account: string) => `a transfer ${to ? 'to' : 'from'} ${account}`,
  /** A transfer between cash and a card or loan, either way (owner, 3 December 2026). */
  aPayment: (to: boolean, account: string) => `a payment ${to ? 'to' : 'from'} ${account}`,
  added: (about: string) => `added ${about}`,
  changed: (about: string) => `changed ${about}`,
  /** Save in the edit row on a row waiting for approval, which the server approved. */
  changedAndApproved: (about: string) => `changed and approved ${about}`,
  deleted: (about: string) => `deleted ${about}`,
  approved: (about: string) => `approved ${about}`,
  markedCleared: (about: string) => `marked ${about} cleared`,
  markedNotCleared: (about: string) => `marked ${about} not cleared`,
  /** Merge and Unmatch (SPEC 4.19), named after the typed row. */
  merged: (about: string) => `merged ${about} with the bank's`,
  unmatched: (about: string) => `unmatched ${about}`,
  gaveCategory: (about: string) => `gave ${about} a category`,
  /** Unallocated chosen in the register's list: the row became income, not a category. */
  markedIncome: (about: string) => `marked ${about} as income`,
  bulkCleared: (n: number) => `marked ${n} cleared`,
  bulkNotCleared: (n: number) => `marked ${n} not cleared`,
  bulkApproved: (n: number) => `approved ${n}`,
  bulkCategory: (n: number) => `gave ${n} a category`,
  bulkIncome: (n: number) => `marked ${n} as income`,
  bulkDeleted: (n: number) => `deleted ${n}`,
  reconciled: (account: string) => `reconciled ${account}`,
  reconciledBalancing: (account: string) => `reconciled ${account} with a balancing transaction`,
  setTo: (category: string, money: string, month: string) => `${category} set to ${money} in ${month}`,
  /** Fund underfunded; `from` names the category the money came from (SPEC 4.6), none for Unallocated. */
  funded: (n: number, month: string, from?: string) => `funded ${n} ${n === 1 ? 'category' : 'categories'}${from ? ` from ${from}` : ''} in ${month}`,
  /** Fund until next pay (SPEC 4.6), from the answer's count of categories it funded and the source, if any. */
  fundedUntilPay: (n: number, from?: string) => `funded ${n} ${n === 1 ? 'category' : 'categories'}${from ? ` from ${from}` : ''} until next pay`,
  moved: (money: string, from: string, to: string, month: string) => `moved ${money} from ${from} to ${to} in ${month}`,
  /** Funding a period (the Now or Plan box): what it added, to which months. */
  fundedPeriod: (money: string, category: string, months: string) => `added ${money} to ${category} in ${months}`,
  /** A hide's clear-out (SPEC 4.6, "Hide"): the allocations it set back; undoing it leaves the category hidden. */
  returnedOnHide: (category: string, month: string) => `returned ${category} to ${L.unallocated} from ${month} on`,
} as const;

/**
 * The monthly buffer (SPEC 2.2, 4.9; mockups/buffer.html): the words around the server's figures. The mark beside its name
 * is `aria-hidden`; `mark` is read as the row's description instead.
 */
export const BUFFER_TEXT = {
  mark: 'This budget’s monthly buffer',
  /** What the buffer does: behind the i icon beside its name, and the why text of its need. */
  about: `Holds the difference between ${L.plan} and ${L.needed} for weekly and fortnightly categories, so they keep round figures.`,
  aboutLabel: 'About the monthly buffer',
  shortSub: 'Buffer for weekly and fortnightly Needs',
  releasesSub: (money: string, month: string) => `Releases ${money} in ${month}`,
  putsIn: (month: string) => `${month} puts in`,
  draws: (month: string) => `${month} draws`,
  putsInWhy: (n: number) => `${L.plan} less ${L.needed} for ${n} weekly and fortnightly ${n === 1 ? 'category' : 'categories'}`,
  drawsWhy: (weeks: number, days: string) => `${weeks} ${days}: weekly and fortnightly categories need a fifth week`,
  fund: (money: string) => `Fund buffer: ${money}`,
  funded: '✓ Buffer funded',
  release: (money: string) => `Release ${money}`,
  /** A long month with nothing to release: the read cannot tell released from nothing to spare, so no tick. */
  nothingToRelease: 'Nothing to release',
  nothingToSpare: 'The buffer has nothing to spare for this month.',
  nothingMore: 'Nothing more to release this month.',
  laterNeedAll: 'Later months need what it holds.',
  /** A month whose Needed for the buffer is zero. */
  nothingToFund: 'Nothing to fund',
  releaseHint: `Goes back to ${L.unallocated}.`,
  /** The release is capped (releaseSetToCents above monthCents): only releaseCents can go, and why, from holdsCents. */
  onlyNow: (release: string) => `Only ${release} can be released now.`,
  laterNeedRest: 'Later months need the rest.',
  allItHolds: 'That is all the buffer holds.',
  comesFrom: 'Where it comes from',
  goesTo: 'Where it goes',
  monthsAhead: 'The months ahead',
  assumption: (from: string, to: string) => `${from} to ${to}, if each short month is funded and each long month released.`,
  neverBelow: (money: string, month: string) => `Never below ${money} (${month}).`,
  shortBy: (money: string, month: string) => `Short by ${money} in ${month}.`,
  /** Why the nominated category is not in effect, by the server's word. No figures. */
  notInEffect: (word: BufferNotInEffect, name: string, mayEdit = true): string => {
    const off = 'The buffer is not in effect:';
    // What to do about it only for someone who may change the budget (SPEC 4.39).
    const words = (why: string, fix: string) => `${off} ${why}.` + (mayEdit ? ` ${fix} in Budget settings.` : '');
    switch (word) {
      case 'hidden': return words(`${name} is hidden`, 'Show it, or choose another');
      case 'hasItems': return words(`${name} holds line items`, 'Choose another');
      case 'notNormal': return words(`${name} is a payment category`, 'Choose another');
      case 'hasNeed': return words(`${name} has a ${L.needed} amount or a need by a date`, 'Remove it, or choose another');
      case 'several': return words('more than one category is set as the buffer', 'Choose one');
    }
  },
  /** The server's words for a Needed amount on the buffer (`buffer_takes_no_need`), shown where Set Needs would be. */
  takesNoNeed: (name: string) => `${name} is the monthly buffer, so it takes no ${L.needed} amount.`,
  chooserNote: 'Lets weekly and fortnightly categories keep round figures: funded in four-week months, it releases the fifth week in long ones.',
  chooserRule: 'Only categories with no Need and no line items can be the buffer.',
} as const;

/**
 * A category's moves list (owner, 3 December 2026; SPEC 4.6, "Changes this month"): the words around the server's lines.
 * Every figure is the server's; nothing here adds up.
 */
export const MOVES_TEXT = {
  heading: 'Changes this month',
  empty: 'None yet.',
  set: (after: string) => `Set to ${after}`,
  movedOut: (name: string) => `Moved to ${name}`,
  movedIn: (name: string) => `Moved from ${name}`,
  funded: 'Funded',
  /** Fund underfunded from a category: the funded category's change, naming where the money came from. */
  fundedFrom: (name: string) => `Funded from ${name}`,
  /** Fund until next pay (owner, 6 December 2026): from Unallocated, or naming the category the money came from. */
  fundedUntilPay: 'Funded until next pay',
  fundedUntilPayFrom: (name: string) => `Funded until next pay from ${name}`,
  /** Fund underfunded from a category: that category's own change. */
  fundedOthers: 'Used to fund underfunded categories',
  /** A hide's clear-out: the allocation set back to Unallocated when the category was hidden. */
  returnedOnHide: `Returned to ${L.unallocated} when hidden`,
  /** An allocation a category change moved with the spending it moved (owner, 5 December 2026), naming the other side when there is one. */
  movedWithSpending: (name: string | null) => (name ? `Moved with spending, with ${name}` : 'Moved with spending'),
  undone: 'Undone',
  redone: 'Redone',
  /** The other side of a move whose category was deleted since. */
  deleted: 'a category since deleted',
  gap: (before: string, after: string) => `Changed outside this list, from ${before} to ${after}`,
  opening: (held: string) => `${held} before this list began`,
} as const;

/**
 * Hide on a category that holds money (owner, 3 and 4 December 2026; mockups/hidden.html, budget.html `hideBox`, windows.js
 * `cat-return`). Amounts are the server's, already formatted.
 */
export const HIDE_TEXT = {
  title: (name: string) => `Hide ${name}`,
  holds: (name: string, amount: string) => `${name} holds ${amount}.`,
  holdsNothing: (name: string) => `${name} holds nothing this month.`,
  /** Later months' allocations add up to more than zero: clearing them gives that back. */
  later: (amount: string) => `Later months' ${amount} goes back to ${L.unallocated} too.`,
  /** They add up to less than zero: clearing them takes that from Unallocated. `amount` is the size, without a sign. */
  laterTakes: (amount: string) => `Its later months take ${amount} from ${L.unallocated} when cleared.`,
  /** They add up to zero, but there are some. */
  laterNetZero: 'It has allocations in later months; they are cleared too.',
  /** What a hide's answer returned, before the hidden toast: later months that added up to more than zero. */
  returned: (amount: string, later: string | null) => `Returned ${amount}${later ? ` and ${later} from later months` : ''} to ${L.unallocated}. `,
  /** Later months that added up to less than zero (`taken` without a sign), with what this month returned, if anything. */
  laterTook: (returned: string | null, taken: string) => (returned
    ? `Returned ${returned} to ${L.unallocated}; clearing later months took ${taken} from it. `
    : `Clearing later months took ${taken} from ${L.unallocated}. `),
  /** Escape or Cancel on a question whose hide is on its way, or Hide pressed again: the hide completes. */
  stillOnWay: (name: string) => `${name} is still being hidden.`,
  /** This month could not be read when Hide was pressed (every read was overtaken by another). */
  notRead: 'Wait for the month to load, then try again.',
  overspent: (name: string, amount: string) => `${name} is overspent by ${amount}. Cover it first.`,
  items: (name: string) => `${name} has line items holding money. Hide each line item first.`,
  /** A line item already hidden still holds money or is overspent: show it and deal with its money first. */
  hiddenItem: (item: string, parent: string, amount: string, holds: boolean) => holds
    ? `${item}, a hidden line item of ${parent}, still holds ${amount}. Show it and return its money first.`
    : `${item}, a hidden line item of ${parent}, is overspent by ${amount}. Show it and cover it first.`,
  /** A line item already hidden holds nothing this month but has allocations in later months. */
  hiddenItemLater: (item: string, parent: string) => `${item}, a hidden line item of ${parent}, has allocations in later months. Show it and hide it again to clear them.`,
  /** Undo and Redo while Hide's question is open. */
  questionOpen: 'Answer the question first',
  go: `Return to ${L.unallocated}, then hide`,
  cover: 'Cover overspending',
  /** The budget page's toast once a category is hidden: `n` is the Hidden list's count afterwards. */
  hidden: (name: string, n: number) => `${name} hidden. Show it from Hidden (${n}).`,
  /** Shown from the Hidden list. */
  shown: (name: string, group: string) => `${name} shown, back in ${group}.`,
  /** The Hidden control under the last group. */
  list: (n: number) => `Hidden (${n})`,
  listTitle: 'Show a hidden category',
  /** For someone who may not change the budget (SPEC 4.39): the list shows none again. */
  listTitleView: 'Hidden categories',
  /** The name panel (mockups/hidden.html). */
  nameButton: 'Rename, hide or edit',
  editCategories: 'Edit categories…',
} as const;

/**
 * The group panel (owner, 4 December 2026; mockups/hidden.html "Group panel") and a group's Delete in the Categories window
 * (mockups/assets/windows.js). Amounts are the server's, already formatted.
 */
export const GROUP_TEXT = {
  nameButton: 'Rename, hide or delete',
  nameLabel: 'Group name',
  panelLabel: (name: string) => `${L.group} ${name}`,
  /** Several overspent categories in the group, named. */
  overspentMany: (names: string) => `${names} are overspent. Cover them first.`,
  /** The toast once a group is hidden: `n` is the Hidden list's count afterwards. */
  hidden: (name: string, n: number) => `${name} hidden. Show its categories from Hidden (${n}).`,
  deleted: (name: string) => `${name} deleted`,
  deleteAsk: (name: string) => `Delete ${name}?`,
} as const;

/** Merge into… in the Categories window (owner, 4 December 2026; mockups/assets/windows.js). Counts are the server's. */
export const MERGE_TEXT = {
  button: 'Merge into…',
  buttonLabel: (name: string) => `Merge ${name} into another category`,
  pickerLabel: (name: string) => `Merge ${name} into`,
  find: 'Type to find a category',
  pickerNote: 'Moves its transactions and allocations there, then deletes it.',
  nothing: 'Nothing matches.',
  go: 'Yes, merge',
  keep: 'Cancel',
  /** The question, from the preview's counts only. */
  ask: (name: string, into: string, moves: string, reconciled: number, need: 'none' | 'moves' | 'targetKeepsOwn' | 'targetTakesNone' | 'targetTakesNoOneOff' | 'targetIsSavings') =>
    `Merge ${name} into ${into}? ${moves}`
    + (reconciled === 0 ? '' : reconciled === 1 ? ' 1 of the transactions is reconciled and stays reconciled.' : ` ${reconciled} of the transactions are reconciled and stay reconciled.`)
    + (need === 'moves' ? ` Its need moves to ${into}.` : need === 'targetKeepsOwn' ? ` Its need is removed: ${into} keeps its own.` : need === 'targetTakesNone' ? ` Its need is removed: ${into} takes no need.`
      : need === 'targetTakesNoOneOff' ? ` Its need is removed: ${into} is a loan's repayment, which repeats, so it takes no need that does not repeat.`
      : need === 'targetIsSavings' ? ` Its need is removed: ${into} is savings, which takes only an amount set aside each week, fortnight or month.` : '')
    + ` ${name} is then deleted. This cannot be undone.`,
  /** What moves: transactions and the months of allocations, or that there is nothing to move. */
  moves: (name: string, into: string, transactions: number, months: number) => {
    const parts = [transactions && `${transactions} ${transactions === 1 ? 'transaction' : 'transactions'}`, months && `the allocations of ${months} ${months === 1 ? 'month' : 'months'}`].filter(Boolean);
    const words = parts.join(' and ');
    // One transaction alone is one thing that moves; anything else is several.
    const verb = parts.length === 1 && transactions === 1 ? 'moves' : 'move';
    return parts.length ? `${words.charAt(0).toUpperCase()}${words.slice(1)} ${verb} to ${into}.` : `${name} holds no transactions or allocations.`;
  },
  done: (name: string, into: string) => `${name} merged into ${into}`,
} as const;

/** The Now and Plan boxes as funding buttons (owner, 2 December 2026); the table is the month only (3 December). */
export const FUND_BOX = {
  nowLabel: `${L.now}, this month`,
  nowWhat: 'Fund this month',
  planLabel: `${L.plan}, a month`,
  planWhat: `Fund to ${L.plan}`,
  cue: 'Fund →',
  done: '✓ Funded',
  /** The Plan box when money held covers Plan with nothing allocated this month (owner, 3 December 2026). */
  covered: 'Covered',
  planHint: `${L.plan}’s extra carries over for five-week months.`,
} as const;

/**
 * Import from YNAB (SPEC 4.11): the headings the report's listed items are grouped under, in the order shown, and which
 * item codes each takes. The words of each item are the server's. A code no group names goes under the last.
 */
export const IMPORT_ITEM_GROUPS: readonly { title: string; takes: (code: string) => boolean }[] = [
  // Written, as plain rows with no category: including rows landed that way because of the other side of a transfer.
  { title: 'Brought across without a category', takes: (c) => c === 'approved-without-category' || /^(rule|split|transfer|other-side)-/.test(c) },
  { title: 'Not changed here', takes: (c) => /^(left|gone|skipped)-/.test(c) },
  { title: 'Needed to set by hand', takes: (c) => c === 'needed-not-brought' },
  { title: 'Possible needs by a date and pays', takes: (c) => c === 'possible-bill-or-pay' },
  // A target on a chosen payment category: for a loan, the action is entering its terms.
  { title: 'Accounts to check', takes: (c) => /^(account|tracking|row-account)-/.test(c) || c === 'loan-without-terms' || c === 'needed-on-payment-category' },
  {
    title: 'Categories and allocations',
    takes: (c) => c === 'category-not-created' || c === 'category-treated-as-uncategorised' || c === 'category-group-gone'
      || c === 'allocation-on-category-with-items' || c === 'allocation-categories-combined' || c === 'unallocated-below-zero',
  },
  { title: 'Other things to know', takes: () => true },
];

/**
 * "If money is short": the priority choices, the list marker (important shows none) and the explain panel's line, whose
 * meaning sits behind an i icon. Important, the default, has no line. Savings is not a choice here: it is the need window's other side
 * (SPEC 4.46), and its row already says "Saving".
 */
export const PRIORITY_OPTION = { critical: 'Critical: fund this first', important: 'Important', flexible: 'Flexible: fund this last' } as const;
/** Savings's own choice in its side of the window (owner, 1 January 2027). */
export const SAVINGS_OPTION = { criticalSavings: 'Critical: put it away first', savings: 'Flexible: put in what is left' } as const;
export const PRIORITY_MARK = { critical: 'critical', criticalSavings: 'critical', important: '', flexible: 'flexible', savings: 'flexible' } as const;
export const PRIORITY_LINE = {
  critical: { name: 'Critical', about: 'Funded first when money is short.' },
  important: null,
  flexible: { name: 'Flexible', about: 'The last of your spending to be funded when money is short.' },
  criticalSavings: { name: 'Savings, critical', about: 'Funded right after critical spending. The balance builds and never lowers the amount.' },
  savings: { name: 'Savings, flexible', about: 'A goal, never short. Funded only when you choose.' },
} as const;
export const PRIORITY_ABOUT_LABEL = 'About priority';
/** Flexible savings's own button (SPEC 4.46): all of Unallocated, in one press. */
export const REST_TEXT = {
  put: (amount: string) => `Put what's left here: ${amount}`,
  stillShort: (amount: string) => `Needs are still short by ${amount}.`,
} as const;

const countOf = (n: number) => `${n} ${n === 1 ? 'category' : 'categories'}`;
/** The whole budget's panel, shown while no category is chosen (owner, 27 December 2026; SPEC 4.46). Every figure and count in it is the server's. */
export const WHOLE_BUDGET_TEXT = {
  back: '‹ Whole budget',
  level: { critical: 'Critical', important: 'Important', flexible: 'Flexible', noNeed: 'No need set', savings: 'You save' },
  aboutSoFar: 'So far: what is entered for this month.',
  aboutMonth: (short: string, month: string) => `${short}: what came in, was spent and was put away in ${month}.`,
  aboutPlan: 'Plan: your pay and needs over a year, averaged to a month.',
  aboutAverage: (months: number) => (months === 0 ? 'Average: starts after your first whole month.'
    : `Average: what really happened, a month, over the last ${months === 1 ? 'whole month' : `${months} whole months`}.`),
  planOver: (amount: string) => `Plan is over by ${amount} a month.`,
  overspent: (n: number) => `${countOf(n)} overspent`,
  short: (n: number) => `${countOf(n)} short`,
  met: 'Every need is met',
  fund: (month: string | null, amount: string) => `Fund ${month ?? 'this month'}: ${amount}`,
  fundUntilPay: (amount: string) => `Fund until next pay: ${amount}`,
} as const;
/** Fund until next pay's link (owner, 6 December 2026): the accessible name is its label; this is only a description. */
/** The (i) beside Days of cash on the budget page (SPEC 4.30). */
export const DAYS_OF_CASH_TIP = 'Cash held, less what you owe on cards, divided by what you spent a day on average over the last 90 days.';
export const UNTIL_PAY_TOOLTIP = 'Funds every category to the day before next pay, most critical first. Asks before taking Unallocated below zero.';
export const FUND_TOOLTIP = 'Tops up underfunded categories, most critical first. Asks before taking Unallocated below zero.';

/** Messages for the codes the server puts on /login?error=, or /phone/?error=, when single sign-on is refused (SPEC 4.1, 4.1d, 4.44). */
export const SIGN_IN_ERROR: Record<string, string> = {
  oidc_no_account: 'Your single sign-on identity has no account here. Ask the administrator to add you.',
  oidc_disabled: 'Your account here has been turned off. Ask the administrator.',
  oidc_failed: 'Single sign-on did not complete. Try again.',
  oidc_setup_required: 'This server has no account yet. Create the first one with a password before using single sign-on.',
  oidc_settings_changed: 'The single sign-on settings changed while you were away. Start again.',
  oidc_link_in_use: 'That single sign-on identity is already connected to another account here.',
  oidc_session_mismatch: 'You were signed in as someone else when single sign-on finished, so nothing was connected. Sign in again and try once more.',
  oidc_reauth_mismatch: 'Single sign-on confirmed a different identity from the one connected to your account. Nothing was changed.',
  oidc_reauth_not_fresh: 'The provider did not ask you to sign in again, so it could not confirm it was you. Try again.',
  oidc_needs_https: 'Single sign-on needs HTTPS. Open this site at its https address; if it is behind a reverse proxy, add the proxy to TRUSTED_PROXIES.',
  // An invite accepted through single sign-on (SPEC 4.1b) comes back to /join?error=<code>.
  invite_invalid: 'This invite link is not valid. Ask for a new one.',
  invite_username_taken: 'Someone took that username while you were signing in. Your invite still works: choose another username.',
};
/** The words for a code the server put on ?error=, or '' for anything else (a crafted link puts nothing on the page). */
export function signInErrorText(code: string | null): string {
  return code && Object.prototype.hasOwnProperty.call(SIGN_IN_ERROR, code) ? SIGN_IN_ERROR[code] ?? '' : '';
}

/**
 * The payee rule an edit of a waiting bank row's payee made (SPEC 4.12, "Made automatically"), worded only from the answer's
 * `ruleMade`.
 */
export const PAYEE_RULE_TEXT = {
  made: (text: string, payeeName: string) => `Rows named ${text} will use ${payeeName}.`,
  moved: (n: number) => (n === 1 ? '1 more waiting row moved.' : `${n} more waiting rows moved.`),
};

/** The payment an edit of a waiting bank row taught its payee (SPEC 4.24), worded only from the answer's `paymentLearned`. */
export const PAYMENT_LEARNED = (payeeName: string, accountName: string) => `${payeeName} will come in as Payment: ${accountName}.`;

/**
 * "Move the allocations too?" (owner, 5 December 2026; SPEC 4.4): asked when a change of category reaches a row dated before this
 * month. The figures beside it are the server's preview (`movesWords`); nothing here adds up.
 */
export const MOVE_ALLOCATIONS_TEXT = {
  question: 'Move past allocations too?',
  keeps: 'Past months keep their figures.',
  /** Said instead of keeps when a month is left out: its figures change, so the promise covers only the months moved. */
  keepsMoved: 'The months moved keep their figures.',
  yes: 'Yes',
  no: 'No',
  cancel: 'Cancel',
  /** A toast's last words after a change that moved them (`withWords`). */
  movedOne: 'Allocations moved.',
  movedMany: 'Allocations moved.',
  /** A tick or bulk clear that gave a past loan payment its payment category, which never moves allocations (owner to confirm). */
  stayedOne: 'Allocations not moved.',
  stayedMany: 'Allocations not moved.',
};
