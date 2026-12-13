// A tracking account's valuations (docs/SPEC.md 4.8 and 4.29) as the invented server answers them: ValuationService's read,
// add, edit and delete, its refusals in its status, code and words, and the first valuation's checks on a new tracking
// account (AccountService). The fixtures stand in for the server, so the read's figures are worked out here by its rules
// (growth by the engine's, ported in growth.ts); the page shows them as given. "The greatest id" is the one added last.
import { ApiError } from '../api';
import type { IsoDate, Valuation, ValuationEdit, ValuationHistory, ValuationRequest } from '../types';
import { shortDateYear } from '../../dates';
import { addMonthsIso, annualRateBp } from './growth';

/** ValuationService's codes and words, copied exactly. */
export const VALUATION_DATE_TAKEN = 'valuation_date_taken';
export const VALUATION_DATE_AFTER_TODAY = 'valuation_date_after_today';
export const VALUATION_BELOW_ZERO = 'valuation_below_zero';
export const dateTakenText = (date: IsoDate) => `There is already a valuation on ${shortDateYear(date)}. Edit that one instead.`;
export const BELOW_NOTHING_TEXT = 'A value cannot be below $0.00.';
export const AFTER_TODAY_TEXT = 'A valuation cannot be dated after today.';
export const ONLY_VALUATION_TEXT = "This is the account's only valuation, and its value comes from it. Add another before deleting this one.";
/** ImportPlanner.MaxCents, through AmountBounds. */
const MAX_CENTS = 1_000_000_000_000;
const beyond = (subject: string) => `${subject} is beyond the largest amount the app can hold.`;

export interface StoredValuation extends Valuation { accountId: string; seq: number }

interface Deps {
  today: IsoDate;
  newId: (prefix: string) => string;
  /** Throws as RequireTrackingAsync does: 404 for no account, 409 for one that is not a tracking account. */
  requireTracking: (accountId: string) => void;
  seed: { accountId: string; date: IsoDate; amountCents: number }[];
}

export function fixtureValuations(d: Deps) {
  let seq = 0;
  // Seeded ids number each account's valuations from its oldest: `v-home-1` ... `v-home-7`.
  const store: StoredValuation[] = d.seed.map((v, i) => ({ id: `v-${v.accountId}-${d.seed.slice(0, i + 1).filter((x) => x.accountId === v.accountId).length}`, ...v, seq: ++seq }));
  const view = (v: StoredValuation): Valuation => ({ id: v.id, date: v.date, amountCents: v.amountCents });
  const of = (accountId: string) => store.filter((v) => v.accountId === accountId);
  /** AccountBalances.Latest: the latest on or before the day, ties to the greatest id. */
  const latestOn = (list: StoredValuation[], day: IsoDate) =>
    list.filter((v) => v.date <= day).sort((a, b) => b.date.localeCompare(a.date) || b.seq - a.seq)[0] ?? null;

  /** DateBounds.Check, then not after today. */
  const checkDate = (date: IsoDate, field: string) => {
    if (!(date >= '1900-01-01' && date <= '2999-12-31')) throw new ApiError(400, `${field} must be between 1900-01-01 and 2999-12-31.`);
    if (date > d.today) throw new ApiError(400, AFTER_TODAY_TEXT, null, VALUATION_DATE_AFTER_TODAY);
    return date;
  };
  /** AmountBounds.Require, then 0 or more. */
  const checkAmount = (cents: number, subject: string) => {
    if (cents > MAX_CENTS || cents < -MAX_CENTS) throw new ApiError(400, beyond(subject));
    if (cents < 0) throw new ApiError(400, BELOW_NOTHING_TEXT, null, VALUATION_BELOW_ZERO);
    return cents;
  };
  const requireDateFree = (accountId: string, date: IsoDate, self: string | null) => {
    if (store.some((v) => v.accountId === accountId && v.date === date && v.id !== self)) throw new ApiError(409, dateTakenText(date), null, VALUATION_DATE_TAKEN);
  };

  return {
    /**
     * The account's value as the side panel shows it: its latest valuation whatever its date (the server's undated
     * `AccountBalances.Latest(g)`), unlike the read's value today.
     */
    valueOf: (accountId: string) => latestOn(of(accountId), '9999-12-31')?.amountCents ?? 0,
    /** ValuationService.HistoryAsync. */
    history(accountId: string): ValuationHistory {
      d.requireTracking(accountId);
      const stored = of(accountId);
      const newestFirst = [...stored].sort((a, b) => b.date.localeCompare(a.date) || b.seq - a.seq);
      const valuations = newestFirst.map((v, i) => {
        const older = newestFirst[i + 1];
        return {
          id: v.id, date: v.date, amountCents: v.amountCents,
          changeCents: older ? v.amountCents - older.amountCents : null,
          growthBp: older ? annualRateBp(older.amountCents, v.amountCents, older.date, v.date) : null,
        };
      });
      const latest = latestOn(stored, d.today);
      const yearAgoDay = addMonthsIso(d.today, -12);
      const then = latestOn(stored, yearAgoDay);
      const value = latest?.amountCents ?? 0;
      const oldest = newestFirst.length > 1 ? newestFirst[newestFirst.length - 1] : undefined;
      const growth = !oldest || !latest ? null : annualRateBp(oldest.amountCents, latest.amountCents, oldest.date, latest.date);
      return {
        valueCents: value,
        latestDate: latest?.date ?? null,
        yearAgo: then ? { date: yearAgoDay, valueCents: then.amountCents } : null,
        yearChangeCents: then ? value - then.amountCents : null,
        growthBp: growth,
        growthSince: growth === null || !oldest ? null : oldest.date,
        valuations,
      };
    },
    /** ValuationService.AddAsync, its checks in order. */
    add(accountId: string, body: ValuationRequest): Valuation {
      if (body.date === undefined || body.date === null) throw new ApiError(400, 'date is required.');
      const date = checkDate(body.date, 'date');
      if (body.amountCents === undefined || body.amountCents === null) throw new ApiError(400, 'amountCents is required.');
      const amount = checkAmount(body.amountCents, 'The value');
      d.requireTracking(accountId);
      requireDateFree(accountId, date, null);
      const v: StoredValuation = { id: d.newId('v'), accountId, date, amountCents: amount, seq: ++seq };
      store.push(v);
      return view(v);
    },
    /** ValuationService.EditAsync: a field left out stays as stored; keeping its own date is no clash. */
    edit(id: string, body: ValuationEdit): Valuation {
      // As PatchBody: a field sent (null included) is read; one left out (undefined drops out of JSON) stays as stored.
      const raw = body as { date?: IsoDate | null; amountCents?: number | null };
      let newDate: IsoDate | null = null, newAmount: number | null = null;
      if (raw.date !== undefined) {
        if (raw.date === null) throw new ApiError(400, 'date cannot be empty.');
        newDate = checkDate(raw.date, 'date');
      }
      if (raw.amountCents !== undefined) {
        if (raw.amountCents === null) throw new ApiError(400, 'amountCents cannot be empty.');
        newAmount = checkAmount(raw.amountCents, 'The value');
      }
      const v = store.find((x) => x.id === id);
      if (!v) throw new ApiError(404, `There is no valuation with id ${id}.`);
      if (newDate !== null && newDate !== v.date) {
        requireDateFree(v.accountId, newDate, v.id);
        v.date = newDate;
      }
      if (newAmount !== null) v.amountCents = newAmount;
      return view(v);
    },
    /** ValuationService.DeleteAsync: never the last. */
    remove(id: string) {
      const v = store.find((x) => x.id === id);
      if (!v) throw new ApiError(404, `There is no valuation with id ${id}.`);
      if (!store.some((x) => x.accountId === v.accountId && x.id !== id)) throw new ApiError(409, ONLY_VALUATION_TEXT);
      store.splice(store.indexOf(v), 1);
    },
    /** AccountService.CreateAsync: a new tracking account's opening figure is its first valuation, held to a valuation's rules. */
    checkFirst(asAt: IsoDate, openingCents: number) {
      checkDate(asAt, 'asAt');
      checkAmount(openingCents, 'The opening figure');
    },
    /** AccountCreation: the first valuation, stored with the account. */
    addFirst(accountId: string, asAt: IsoDate, openingCents: number) {
      store.push({ id: d.newId('v'), accountId, date: asAt, amountCents: openingCents, seq: ++seq });
    },
  };
}
