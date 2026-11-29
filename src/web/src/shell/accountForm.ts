import type { AccountGroup } from '../api/types';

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
export interface LoanFields { rate: string; rateFrom: string; repay: string; every: string; nextDue: string; offset: string }

/**
 * Whether the loan terms were touched. Untouched terms are not sent, so a loan
 * whose rate the server reports as null can still be renamed.
 */
export function loanChanged(before: LoanFields, after: LoanFields): boolean {
  const fields: (keyof LoanFields)[] = ['rate', 'rateFrom', 'repay', 'every', 'nextDue', 'offset'];
  return fields.some((k) => before[k] !== after[k]);
}
