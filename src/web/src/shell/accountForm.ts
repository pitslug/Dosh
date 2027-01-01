import type { Account, AccountGroup, LoanFrequency, LoanTerms, LoanTermsRequest } from '../api/types';
import { takesBankFeed } from '../bankFeed/logic';
import type { ACCOUNT_KIND_OPTIONS } from '../labels';
import { centsToEntry, parseAmountEntry, parseRateBasisPoints } from '../money';

/**
 * The opening balance to send, from the figure typed (always read as a positive
 * amount). Money owed is negative (SPEC 2.4): a loan always owes, a card owes
 * unless the user says it is in credit, a cash or tracking figure is as typed.
 */
export function openingCents(group: AccountGroup, typedCents: number, cardInCredit: boolean): number {
  const amount = Math.abs(typedCents);
  if (group === 'loan') return -amount;
  if (group === 'credit') return cardInCredit ? amount : -amount;
  return typedCents;
}

/** The loan fields of the account form. */
export interface LoanFields { rate: string; rateFrom: string; repay: string; every: LoanFrequency; nextDue: string; offset: string }

/** The loan fields as the server's terms give them; empty for a loan with none. `rateFrom` is where a new rate's date begins. */
export function loanFields(loan: LoanTerms | null | undefined, rateFrom = ''): LoanFields {
  return {
    // Basis points read like cents: 550 -> "5.50".
    rate: loan && loan.rateBasisPoints !== null ? centsToEntry(loan.rateBasisPoints) : '', rateFrom,
    repay: loan ? centsToEntry(loan.repaymentCents) : '', every: loan?.frequency ?? 'monthly',
    nextDue: loan?.nextDue ?? '', offset: loan?.offsetAccountId ?? '',
  };
}

export type Kind = (typeof ACCOUNT_KIND_OPTIONS)[number]['value'];
const TRACKING: readonly string[] = ['property', 'super', 'investment', 'other'];
export const groupOf = (k: Kind): AccountGroup => (TRACKING.includes(k) ? 'tracking' : (k as AccountGroup));

/** The account dialog's form. */
export interface Form extends LoanFields {
  name: string; kind: Kind; amount: string; asAt: string;
  inCredit: boolean;
}
/** The fields of the form a person changed. `rateFrom` has no box in the account dialog. */
export type ChangedForm = Partial<Omit<Form, 'rateFrom'>>;

/** The fields that differ from how the form started: what the dialog keeps while the browser is away at openfeed. */
export function changedFields(initial: Form, f: Form): ChangedForm {
  const { rateFrom: _unused, ...fields } = f;
  void _unused;
  return Object.fromEntries(Object.entries(fields).filter(([k, v]) => initial[k as keyof Form] !== v));
}

/**
 * The form as it starts now, with the fields changed before a trip to openfeed laid over it (docs/SPEC.md 4.18), so one that
 * was not touched shows, and sends, what the account holds now. The kind is a new account's own from the return's address;
 * an existing account's is laid over only while it may still change, and to one that takes a feed, or the box come back to
 * would not be there.
 */
export function withChanged(initial: Form, changed: ChangedForm | undefined, account: Account | undefined): Form {
  const { kind, ...rest } = changed ?? {};
  const takesKind = kind !== undefined && account !== undefined && !account.hasTransactions && takesBankFeed(groupOf(kind));
  return { ...initial, ...rest, ...(takesKind ? { kind } : {}) };
}

/**
 * Whether the loan terms were touched. Untouched terms are not sent, so a loan
 * whose rate the server reports as null can still be renamed.
 */
export function loanChanged(before: LoanFields, after: LoanFields): boolean {
  const fields: (keyof LoanFields)[] = ['rate', 'rateFrom', 'repay', 'every', 'nextDue', 'offset'];
  return fields.some((k) => before[k] !== after[k]);
}

/**
 * The loan terms to send (SPEC 4.8): null when a loan with terms was not touched. The repayment need is the only holder
 * of a loan's schedule, so the next repayment is sent only when the owner edited it, or with a loan's first terms
 * (`hasTerms` false), which need one. Left out, the server keeps the need's schedule as it is.
 * The rate likewise goes only when it changed or with first terms, so a rate somebody else has just set is never sent back.
 */
export function loanTermsBody(initial: LoanFields, f: LoanFields, hasTerms: boolean): LoanTermsRequest | null | 'invalid' {
  if (hasTerms && !loanChanged(initial, f)) return null;
  const rate = parseRateBasisPoints(f.rate);
  const repay = parseAmountEntry(f.repay, 0);
  const sendsRate = !hasTerms || (f.rate !== initial.rate && (rate === null || rate !== parseRateBasisPoints(initial.rate)));
  if ((sendsRate && rate === null) || repay === null || repay <= 0) return 'invalid';
  const sendsDate = !hasTerms || f.nextDue !== initial.nextDue;
  if (sendsDate && !f.nextDue) return 'invalid';
  return {
    ...(sendsRate && rate !== null ? { rateBasisPoints: rate } : {}), repaymentCents: repay, frequency: f.every, offsetAccountId: f.offset || null,
    ...(sendsDate ? { nextDue: f.nextDue } : {}),
  };
}
