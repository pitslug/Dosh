// The invented server's answers to the three import calls (SPEC 4.11). Nothing here talks to YNAB or any other service:
// every plan, row and figure is invented. The fixture changes none of the budget's own rows; a successful Apply only
// records the plan the budget came from (`importSourceId` in the budget list), as the real server does, so opening the
// dialog again shows a re-run. A full page load forgets it.
//
// The token typed into the dialog picks what the invented server answers, so each state can be seen in
// `npm run dev:fixtures` (Budget settings, Import from YNAB). Every one is obviously fake:
//
//   fake-token-first          a first import with a rich report (also any other well-formed token)
//   fake-token-rerun          a run on a budget brought in before: updates, deletions and rows left alone, and the
//                             "Also replace allocations" tick box
//   fake-token-stop           an export that cannot be imported: a plain reason and nothing to apply
//   fake-token-unbalanced     a first import with two loans whose transactions do not add up to YNAB's balance: a
//                             warning above Apply, which still applies
//   fake-token-changed        the first Apply finds the plan changed since the preview (409 plan-changed, new report)
//   fake-token-no-answer      Apply is applied, then no answer comes back
//   fake-token-other-account  a token whose list leaves out the budget this one was imported from
//   fake-token-refused        a token YNAB does not accept (400)
//   fake-token-busy           another import is running (409 import-busy, a retry)
//   fake-token-clash          a clash with another change (409 try-again on Apply, a retry)
//   fake-token-unreachable    YNAB cannot be reached (502, a retry)
//   fake-token-unreadable     YNAB's answer cannot be read (502 source-unreadable)
//   fake-token-too-large      YNAB's answer is too large (502 source-too-large)
//   fake-token-limit          YNAB's hourly limit (503)
//   anything with a space     not a token at all (400)
//
// A first import offers two payment category choices (a loan and a card); choosing one previews again with it, and a
// choice the report does not offer is refused with the server's one 400.
import { ApiError } from '../api';
import type {
  ImportApplyRequest, ImportKindCounts, ImportPaymentCategoryChoice, ImportPlanChoice, ImportPreviewRequest, ImportReport, ImportReportItem,
  ImportUnbalancedLine,
} from '../types';

export const FIXTURE_YNAB_TOKENS = {
  first: 'fake-token-first',
  rerun: 'fake-token-rerun',
  stop: 'fake-token-stop',
  unbalanced: 'fake-token-unbalanced',
  changed: 'fake-token-changed',
  noAnswer: 'fake-token-no-answer',
  otherAccount: 'fake-token-other-account',
  refused: 'fake-token-refused',
  busy: 'fake-token-busy',
  clash: 'fake-token-clash',
  unreachable: 'fake-token-unreachable',
  unreadable: 'fake-token-unreadable',
  tooLarge: 'fake-token-too-large',
  limit: 'fake-token-limit',
} as const;

/** The first invented plan, the one the fixture reports describe. */
export const FIXTURE_YNAB_PLAN_NAME = 'Pinecone Lane household';
export const FIXTURE_YNAB_PLAN_ID = '00000000-0000-4000-8000-00000000f001';

// The server's fixed words (src/Api/Import), repeated so the fixture answers as it does.
const BAD_TOKEN = 'That is not a YNAB personal access token. Paste the token exactly as YNAB shows it.';
const REFUSED = 'YNAB did not accept that token.';
const UNREACHABLE = 'YNAB could not be reached.';
const LIMIT = "YNAB's hourly limit has been reached. Try again later.";
const NOT_ADMIN = 'Only an administrator can import.';
const NOT_LISTED = 'That budget is not one this token can read in YNAB.';
const BAD_PLAN = 'Choose one of your budgets in YNAB from the list.';
const HASH_REQUIRED = 'Preview the import first: planHash is required.';
const PLAN_CHANGED = 'YNAB or this budget changed since the preview. Nothing was imported; read the new preview and apply again.';
const STOPPED = 'The import was stopped: Everyday has a balance of $1,254.50 in YNAB but the export holds none of its transactions, so the export is incomplete. Nothing was imported.';
const BUSY = 'Another import is running. Try again when it has finished.';
const TRY_AGAIN = 'This change clashed with another change saved at the same time. Nothing was saved; try again.';
const UNREADABLE = "YNAB's answer could not be read.";
const TOO_LARGE = "YNAB's answer is too large to import.";
const OTHER_PLAN = 'This budget was imported from a different budget in YNAB. Import that one into a new, empty budget instead.';
const CHOICE_REFUSED = "Choose payment categories from the preview's lists. Preview again.";
const CHOICE_REFUSED_CODE = 'payment-choice-refused';

const PLANS: ImportPlanChoice[] = [
  { id: FIXTURE_YNAB_PLAN_ID, name: FIXTURE_YNAB_PLAN_NAME, firstMonth: '2024-07-01', lastMonth: '2026-12-01' },
  { id: '00000000-0000-4000-8000-00000000f002', name: 'Old flat share', firstMonth: '2021-02-01', lastMonth: '2023-11-01' },
];

const k = (created: number, updated = 0, deleted = 0, leftAlone = 0): ImportKindCounts => ({ created, updated, deleted, leftAlone });

function firstReport(): ImportReport {
  const items: ImportReportItem[] = [
    { code: 'approved-without-category', text: 'The transaction of -$42.00 on 2026-11-03 at Corner Bakery has no category, so it waits for one here, uncleared.' },
    { code: 'rule-IncomeNotOnCash', text: 'The transaction of $15.00 on 2026-10-21 in Everyday Visa was brought across as a plain row with no category, waiting for approval: income cannot be recorded on a credit card.' },
    { code: 'split-income-line', text: 'The split of -$120.00 on 2026-09-12 at Market Hall was brought across as a plain row with no category, waiting for approval: one of its lines is income, which a split cannot hold here.' },
    { code: 'transfer-sides-disagree', text: 'The transfer of -$500.00 on 2026-08-01 in Everyday was brought across as a plain row with no category, waiting for approval: the two sides of this transfer do not agree.' },
    { code: 'needed-not-brought', text: 'Holiday had a balance to reach by a date ($3,000.00 by 2027-06-01) in YNAB. Nothing here matches it, so it has no Needed; set one by hand.' },
    { code: 'needed-not-brought', text: 'Gifts had a yearly amount ($600.00) in YNAB. Nothing here matches it, so it has no Needed; set one by hand.' },
    { code: 'possible-bill-or-pay', text: 'Harbour Energy: -$310.00 every 3 months, next 2027-01-14. It was not brought across; add it as a need by a date or a pay if you want.' },
    { code: 'possible-bill-or-pay', text: 'Pay from Riverbend Joinery: $2,450.00 every 2 weeks, next 2026-12-18. It was not brought across; add it as a need by a date or a pay if you want.' },
    { code: 'loan-without-terms', text: 'Car loan was brought across as a loan with no terms. Enter its rate and repayment.' },
    { code: 'account-left-open', text: 'Old savings is closed in YNAB but its balance is $12.40, so it was left open.' },
    { code: 'account-payment-category-matched', text: 'Bayside Rewards card payment in YNAB became the payment category of the Bayside Rewards card here.' },
    { code: 'unallocated-below-zero', text: 'In 2025-03, more was allocated than there was money: Unallocated ends at -$85.00.' },
    { code: 'name-cut', text: 'The payee A very long payee name from a card statement that… was longer than 100 characters and was cut short.' },
  ];
  for (let n = 1; n <= 8; n++)
    items.push({ code: 'rule-SplitLinesDoNotAddUp', text: `The split of -$${20 + n}.00 on 2026-0${n}-15 at Variety Corner was brought across as a plain row with no category, waiting for approval: the split lines must add up to the amount.` });
  return {
    planHash: '', firstImport: true, applied: false,
    counts: { accounts: k(6), categoryGroups: k(5), categories: k(31), transactions: k(1284), allocations: k(612) },
    items,
    balances: [
      { account: 'Everyday', hereCents: 120450, sourceCents: 120450, causes: [] },
      { account: 'Everyday Visa', hereCents: -41250, sourceCents: -41250, causes: [] },
    ],
    unbalanced: [],
    available: [
      { category: 'Everyday Visa payment', hereCents: 41250, sourceCents: 39800 },
      { category: 'Car rego', hereCents: -2000, sourceCents: 0 },
    ],
    // A loan and a card no category in YNAB is named like: either may take one of these as its payment category.
    paymentChoices: [
      { accountId: 'fx-acct-car-loan', accountName: 'Car loan', kind: 'loan', categoryId: null },
      { accountId: 'fx-acct-store-card', accountName: 'Harbour Store card', kind: 'card', categoryId: null },
    ],
    paymentCandidates: [
      { categoryId: 'fx-cat-car-repayments', name: 'Car repayments', groupName: 'Bills', hidden: false },
      { categoryId: 'fx-cat-rent', name: 'Rent', groupName: 'Bills', hidden: false },
      { categoryId: 'fx-cat-groceries', name: 'Groceries', groupName: 'Everyday', hidden: false },
      { categoryId: 'fx-cat-store-fund', name: 'Store card fund', groupName: 'Old things', hidden: true },
    ],
  };
}

/** Cents as the server's report writes them (CentsText): "-$1,234.50". */
function centsText(c: number): string {
  const abs = Math.abs(c);
  return `${c < 0 ? '-' : ''}$${String(Math.floor(abs / 100)).replace(/\B(?=(\d{3})+(?!\d))/g, ',')}.${String(abs % 100).padStart(2, '0')}`;
}

/**
 * The server's words for an account whose transactions do not add up to YNAB's balance, on the run that creates it: in
 * the preview's tense or the applied report's, and for a closed account at zero (which the import closes) without asking
 * for a reconcile.
 */
/** The server's `ImportPlanner.LoanInterestNote`, said after a loan's line. */
const LOAN_INTEREST_NOTE = " YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.";

function unbalancedLine(accountId: string, account: string, transactionsCents: number, sourceCents: number, closing: boolean, applied: boolean, loan = true): ImportUnbalancedLine {
  const money = centsText(transactionsCents);
  const middle = closing
    ? `It ${applied ? 'was' : 'will be'} brought across as its transactions stand, at ${money}, and closed; nothing needs correcting.`
    : applied
      ? `It was brought across as its transactions stand, so its balance here is ${money}. Reconcile it to correct the difference.`
      : `It will be brought across as its transactions stand, so its balance here will be ${money}. Reconcile it after the import to correct the difference.`;
  const text = `${account}'s transactions add up to ${money}, but YNAB shows ${centsText(sourceCents)}: `
    + `${centsText(Math.abs(sourceCents - transactionsCents))} apart. ${middle}${loan ? LOAN_INTEREST_NOTE : ''}`;
  return { accountId, account, transactionsCents, sourceCents, differenceCents: sourceCents - transactionsCents, unapproved: 0, matchesPart: null, hereCents: transactionsCents, text };
}

const unbalancedLines = (applied: boolean): ImportUnbalancedLine[] => [
  unbalancedLine('fx-acct-home-loan', 'Bayview Home Loan', -41238055, -41329120, false, applied),
  unbalancedLine('fx-acct-old-ute-loan', 'Old Ute Loan', 0, -8410, true, applied),
];

/** A first import where an open home loan and a closed loan do not add up: YNAB's loan balance holds interest its transactions do not. */
function unbalancedReport(): ImportReport {
  const report = firstReport();
  report.unbalanced = unbalancedLines(false);
  report.balances.push(
    { account: 'Bayview Home Loan', hereCents: -41238055, sourceCents: -41329120, causes: ['its transactions in YNAB add up to -$412,380.55, not its balance there'] },
    { account: 'Old Ute Loan', hereCents: 0, sourceCents: -8410, causes: ['its transactions in YNAB add up to $0.00, not its balance there'] },
  );
  return report;
}

/**
 * The owner's payment category choices applied to a report, as the server plans them: each must pair an account and a
 * category the report offers, no account and no category twice; anything else is the server's one refusal.
 */
function withChoices(report: ImportReport, choices: ImportPaymentCategoryChoice[], inEffect: ReadonlySet<string>): string {
  const accounts = new Set<string>();
  const categories = new Set<string>();
  const made: ImportPaymentCategoryChoice[] = [];
  for (const c of choices) {
    // Already in effect (applied before, the answer perhaps lost): accepted, and changes nothing.
    if (inEffect.has(`${c.accountId}=${c.categoryId}`)) continue;
    made.push(c);
    const line = report.paymentChoices.find((x) => x.accountId === c.accountId);
    const candidate = report.paymentCandidates.find((x) => x.categoryId === c.categoryId);
    if (!line || !candidate || accounts.has(c.accountId) || categories.has(c.categoryId)) throw new ApiError(400, CHOICE_REFUSED, null, CHOICE_REFUSED_CODE);
    accounts.add(c.accountId);
    categories.add(c.categoryId);
    line.categoryId = c.categoryId;
    report.counts.categories.created -= 1;
    report.items.push({
      code: 'account-payment-category-matched',
      text: `You chose the category ${candidate.name} in YNAB as the payment category for the ${line.kind} ${line.accountName}.`,
    });
  }
  return made.map((c) => `-${c.accountId}=${c.categoryId}`).join('');
}

function rerunReport(): ImportReport {
  return {
    planHash: '', firstImport: false, applied: false,
    counts: { accounts: k(0, 0, 0, 1), categoryGroups: k(0), categories: k(1), transactions: k(14, 3, 2, 2), allocations: k(0) },
    items: [
      { code: 'left-edited-here', text: 'The transaction of -$60.00 on 2026-11-28 in Everyday was left as it is: it was changed here. YNAB differs in: memo, category.' },
      { code: 'left-reconciled-here', text: 'The transaction of -$12.50 on 2026-11-02 in Everyday was left as it is: it is reconciled here. YNAB differs in: amount.' },
      { code: 'account-not-in-export', text: 'Old savings is not in the export (deleted or left out in YNAB). Nothing in it was changed.' },
      { code: 'category-not-created', text: 'Pet insurance is not here. Nothing brought across uses it, so it was not created.' },
    ],
    balances: [
      { account: 'Everyday', hereCents: 184520, sourceCents: 190520, causes: ['1 transaction changed here', '1 transaction reconciled here'] },
      { account: 'Everyday Visa', hereCents: -38000, sourceCents: -38000, causes: [] },
    ],
    unbalanced: [],
    available: [{ category: 'Groceries', hereCents: 18400, sourceCents: 24400 }],
    paymentChoices: [],
    paymentCandidates: [],
  };
}

/**
 * One budget's invented import server. `isAdmin` is asked on every call, as the server's admin filter does; `source` reads
 * and records the plan the budget was imported from, which the budget list shows as `importSourceId`.
 */
export function fixtureYnabImport(isAdmin: () => boolean, source: { get: () => string | null; set: (planId: string) => void }) {
  // How far YNAB has "moved on" since a preview: the changed token moves it once, on the first Apply.
  let drift = 0;
  let drifted = false;
  // The payment category choices an Apply brought across, as "account=category".
  const applied = new Set<string>();

  const check = (token: string) => {
    if (!isAdmin()) throw new ApiError(403, NOT_ADMIN);
    const t = token.trim();
    if (!/^[A-Za-z0-9_-]{1,200}$/.test(t)) throw new ApiError(400, BAD_TOKEN);
    if (t === FIXTURE_YNAB_TOKENS.refused) throw new ApiError(400, REFUSED);
    if (t === FIXTURE_YNAB_TOKENS.unreachable) throw new ApiError(502, UNREACHABLE);
    if (t === FIXTURE_YNAB_TOKENS.unreadable) throw new ApiError(502, UNREADABLE, null, 'source-unreadable');
    if (t === FIXTURE_YNAB_TOKENS.tooLarge) throw new ApiError(502, TOO_LARGE, null, 'source-too-large');
    if (t === FIXTURE_YNAB_TOKENS.limit) throw new ApiError(503, LIMIT);
    return t;
  };
  const listFor = (token: string) => (token === FIXTURE_YNAB_TOKENS.otherAccount ? PLANS.filter((p) => p.id !== FIXTURE_YNAB_PLAN_ID) : PLANS);

  const plan = (body: ImportPreviewRequest): ImportReport => {
    const token = check(body.token);
    if (token === FIXTURE_YNAB_TOKENS.busy) throw new ApiError(409, BUSY, null, 'import-busy');
    if (!/^[0-9a-f-]{36}$/.test(body.planId ?? '')) throw new ApiError(400, BAD_PLAN);
    if (!listFor(token).some((p) => p.id === body.planId)) throw new ApiError(400, NOT_LISTED);
    // The target check: once imported, a budget takes only the plan it came from (no code, as the server answers it).
    const imported = source.get();
    if (imported !== null && imported !== body.planId) throw new ApiError(409, OTHER_PLAN);
    if (token === FIXTURE_YNAB_TOKENS.stop) throw new ApiError(409, STOPPED, null, 'import-stopped');
    const rerun = token === FIXTURE_YNAB_TOKENS.rerun || imported !== null;
    const report = rerun ? rerunReport() : token === FIXTURE_YNAB_TOKENS.unbalanced ? unbalancedReport() : firstReport();
    const replace = body.replaceAllocations === true;
    if (replace && rerun) report.counts.allocations = k(612, 0, 4);
    if (drift > 0) report.counts.transactions.created += 2 * drift;
    const chosen = withChoices(report, body.paymentCategories ?? [], applied);
    report.planHash = `fx-${rerun ? 'rerun' : token === FIXTURE_YNAB_TOKENS.unbalanced ? 'unbalanced' : 'first'}-${replace ? 'replace' : 'keep'}-${drift}${chosen}`;
    return report;
  };

  return {
    plans: (token: string): ImportPlanChoice[] => listFor(check(token)),
    preview: (body: ImportPreviewRequest): ImportReport => plan(body),
    apply: (body: ImportApplyRequest): ImportReport => {
      const token = check(body.token);
      if (token === FIXTURE_YNAB_TOKENS.clash) throw new ApiError(409, TRY_AGAIN, null, 'try-again');
      if (!body.planHash?.trim()) throw new ApiError(400, HASH_REQUIRED);
      if (token === FIXTURE_YNAB_TOKENS.changed && !drifted) { drifted = true; drift++; }
      const now = plan(body);
      if (now.planHash !== body.planHash.trim()) throw new ApiError(409, PLAN_CHANGED, null, 'plan-changed', { detail: PLAN_CHANGED, code: 'plan-changed', report: now });
      source.set(body.planId);
      for (const c of body.paymentCategories ?? []) applied.add(`${c.accountId}=${c.categoryId}`);
      // Applied, but the answer never arrives: the client hears only that the request failed.
      if (token === FIXTURE_YNAB_TOKENS.noAnswer) throw new TypeError('Failed to fetch');
      return { ...now, applied: true, unbalanced: now.unbalanced.length > 0 ? unbalancedLines(true) : [] };
    },
  };
}
