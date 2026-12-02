// Every user-facing term the app uses for its own concepts lives here, so a
// name can change in one place (brief 9.1). The app's display name is not here:
// it comes from GET /api/auth/config.

export const L = {
  unallocated: 'Unallocated',
  needed: 'Needed',
  allocated: 'Allocated',
  spent: 'Spent',
  available: 'Available',
  underfunded: 'Underfunded',
  fundedAhead: 'Funded ahead',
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
  allAccounts: 'All accounts',
  settings: 'Settings',
  budgetSettings: 'Budget settings',
  newBudget: 'New budget',
  setUpPay: 'Set up pay',
  signOut: 'Sign out',

  now: 'Now',
  plan: 'Plan',
  actual: 'actual',
  averaged: 'averaged',

  cleared: 'Cleared',
  notCleared: 'Not cleared',
  balance: 'Balance',
  runningTotal: 'Running total',
  reconcile: 'Reconcile',
  transfer: 'Transfer',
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
  planNote: `Every column is the same averaged amount. Switch to ${L.now} to see when money is really needed.`,
} as const;
export const payFlagText = (names: string[]): string => `${L.pay}: ${names.join(', ')}`;

export const SCALE_LABEL = { week: 'Week', fortnight: 'Fortnight', month: 'Month', year: 'Year' } as const;

export const STATUS_TEXT = { covered: 'Covered', short: 'Short this month', overspent: 'Overspent' } as const;

/** The side panel's dot: an account's transactions waiting for approval or a category (the server's attentionCount). */
export const attentionText = (count: number): string => `${count} transaction${count === 1 ? '' : 's'} to approve or categorise`;
/** The same dot on a collapsed group heading, which says no number: the client adds up no counts. */
export const GROUP_ATTENTION_TEXT = 'Holds transactions to approve or categorise';

export const STATE_TEXT = {
  uncleared: 'Entered, not at the bank yet',
  cleared: 'Cleared by the bank',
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

export const COMING_LATER = 'Coming in a later version';

/**
 * Undo and redo (SPEC 4.14): the buttons, their titles, the toast, and the words for each step. A step's words are built
 * from what was on screen and the server's counts; the client works out no figure for them.
 */
export const UNDO_TEXT = {
  undo: 'Undo',
  redo: 'Redo',
  nothingTo: (direction: 'undo' | 'redo') => `Nothing to ${direction}`,
  rowOpen: 'Save or cancel the row first',
  amountOpen: 'Finish the amount first',
  done: (direction: 'undo' | 'redo', label: string) => `${direction === 'undo' ? 'Undone' : 'Redone'}: ${label}`,
  keyLegend: 'undo',

  /** "Woolworths, $45.20", or "a transfer to Savings, $200.00". */
  about: (who: string, money: string) => `${who}, ${money}`,
  aTransaction: 'a transaction',
  anotherAccount: 'another account',
  aTransfer: (to: boolean, account: string) => `a transfer ${to ? 'to' : 'from'} ${account}`,
  added: (about: string) => `added ${about}`,
  changed: (about: string) => `changed ${about}`,
  /** Save in the edit row on a row waiting for approval, which the server approved. */
  changedAndApproved: (about: string) => `changed and approved ${about}`,
  deleted: (about: string) => `deleted ${about}`,
  approved: (about: string) => `approved ${about}`,
  markedCleared: (about: string) => `marked ${about} cleared`,
  markedNotCleared: (about: string) => `marked ${about} not cleared`,
  unlocked: (about: string) => `unlocked ${about}`,
  gaveCategory: (about: string) => `gave ${about} a category`,
  /** Unallocated chosen in the register's list: the row became income, not a category. */
  markedIncome: (about: string) => `marked ${about} as income`,
  bulkCleared: (n: number) => `marked ${n} cleared`,
  bulkNotCleared: (n: number) => `marked ${n} not cleared`,
  bulkApproved: (n: number) => `approved ${n}`,
  bulkCategory: (n: number) => `gave ${n} a category`,
  bulkDeleted: (n: number) => `deleted ${n}`,
  reconciled: (account: string) => `reconciled ${account}`,
  reconciledBalancing: (account: string) => `reconciled ${account} with a balancing transaction`,
  setTo: (category: string, money: string, month: string) => `${category} set to ${money} in ${month}`,
  funded: (n: number, month: string) => `funded ${n} ${n === 1 ? 'category' : 'categories'} in ${month}`,
  moved: (money: string, from: string, to: string, month: string) => `moved ${money} from ${from} to ${to} in ${month}`,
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

/** "If money is short": the priority choices, the list marker (important shows none) and the explain panel's line. */
export const PRIORITY_OPTION = { critical: 'Critical: fund this first', important: 'Important', flexible: 'Flexible: fund this last' } as const;
export const PRIORITY_MARK = { critical: 'critical', important: '', flexible: 'flexible' } as const;
export const PRIORITY_LINE = {
  critical: 'Critical: funded first when money is short.',
  important: 'Important: funded after critical categories.',
  flexible: 'Flexible: funded last when money is short.',
} as const;
export const FUND_TOOLTIP = 'Tops up underfunded categories from Unallocated, most critical first.';

/** Messages for the codes the server puts on /login?error= when single sign-on is refused (SPEC 4.1, 4.1d). */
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
