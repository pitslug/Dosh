// The bank feed's client-side words and the return from openfeed (docs/SPEC.md 4.18, "Web client"; mockups/assets/common.js).
// A state's words come from the server; the client words only the callback's redirect codes, the connected notice and
// the side panel's descriptions.
import { toIso } from '../dates';
import type { KeyboardEvent } from 'react';
import type { AccountGroup, BankAccountChoice, BankFeedLinkView, IsoDate } from '../api/types';

/** Words for a refused connect, shown on return (`?bankFeedError=<code>`). Only these codes get words. */
const BANK_FEED_ERRORS: Readonly<Record<string, string>> = {
  declined: 'The bank was not connected, so nothing was changed. Choose Connect a bank… to try again.',
  state_invalid: 'That connection attempt had expired or was already used. Choose Connect a bank… to start again.',
  issuer_mismatch: 'The answer did not come from openfeed, so it was ignored. Choose Connect a bank… to start again.',
  exchange_failed: 'openfeed did not finish the connection. Try again in a few minutes.',
  not_admin: 'Only an administrator can connect a bank.',
};
export const BANK_FEED_CONNECTED = 'Bank connected. Choose one of its accounts below.';
/** On return from a Reconnect of a link that still names its bank account. */
export const BANK_FEED_RECONNECTED = 'Bank reconnected.';
/** Sync now answered, but with no newer sync and the feed not stopped: the pull did not run (openfeed did not answer). */
export const SYNC_NOT_UPDATED = 'The bank feed could not be updated just now. Try again in a few minutes.';
/** Connect answered an address the page will not go to. */
export const UNSAFE_ADDRESS = 'The address to connect the bank was not secure, so the page did not go there. Try again.';

/** The side panel's descriptions of a stopped feed: an admin's, and a member's. */
export const FEED_STOPPED_TEXT = 'Bank feed stopped';
export const FEED_STOPPED_MEMBER_TEXT = 'Bank feed stopped. An admin can fix this.';
/** An account page's strip, for a member. */
export const FEED_STOPPED_PAGE_MEMBER_TEXT = 'This account’s bank feed has stopped. An admin can fix this.';
export const GROUP_FEED_TEXT = 'Holds an account whose bank feed stopped';


/** A callback code's words, or null for a code the client does not know. */
export function errorWords(code: string | null): string | null {
  return code !== null && Object.prototype.hasOwnProperty.call(BANK_FEED_ERRORS, code) ? BANK_FEED_ERRORS[code] ?? null : null;
}

/**
 * Whether the browser may go to the address Connect answered: https only, except the page's own origin in fixtures mode
 * (the invented server answers straight back to the page).
 */
export function safeToLeaveFor(url: string, origin: string, fixtures: boolean): boolean {
  let parsed: URL;
  try { parsed = new URL(url, origin); } catch { return false; }
  return parsed.protocol === 'https:' || (fixtures && parsed.origin === origin);
}

/** A held Enter on a button that writes does nothing: its repeats are prevented, so they never click. */
export function ignoreHeldEnter(e: KeyboardEvent<HTMLElement>): void {
  if (e.key === 'Enter' && e.repeat) e.preventDefault();
}

/** "Example Bank · Bills Saver · ••4410", leaving out what the bank did not give. */
export function bankLabel(b: { institution: string | null; name: string; maskedNumber: string | null }): string {
  return [b.institution, b.name, b.maskedNumber].filter((x): x is string => !!x).join(' · ');
}

/** Whether an account of this kind may take a bank feed, as the server's BankLinking.TakesFeed (docs/SPEC.md 4.18, 4.22). */
export const takesBankFeed = (group: AccountGroup): boolean => group === 'cash' || group === 'credit' || group === 'loan';

/** The Bank feed box's choice: None, the account's own link, or a listed bank account (`choiceKey`). */
export const FEED_NONE = '';
export const FEED_OWN = 'own';
export const choiceKey = (c: BankAccountChoice) => `${c.connectionId}|${c.bankAccountId}`;
/** A link that can pull now (working, or not updating): it offers Sync now and its Start date box (docs/SPEC.md 4.18). */
export const canPull = (view: BankFeedLinkView): boolean => view.state === 'working' || view.state === 'notUpdating';

/** Which account dialog to reopen on return: an account's, or a new account of a kind that takes a feed. */
export type FeedFor = { mode: 'edit'; id: string } | { mode: 'add'; kind: 'cash' | 'credit' };

/** The query parameter, kept in `returnTo`, that names the dialog to reopen. Nothing else is kept: no name, no token. */
export const FEED_FOR_PARAM = 'bankFeedFor';
const RETURN_PARAMS = [FEED_FOR_PARAM, 'bankFeed', 'bankFeedError'];
const ACCOUNT_ID = /^[A-Za-z0-9-]{1,64}$/;

/** Connect's `returnTo`: the page's path in this budget, with which dialog to reopen. */
export function connectReturnTo(pathname: string, target: FeedFor): string {
  const value = target.mode === 'add' ? `new-${target.kind}` : target.id;
  return `${pathname}?${FEED_FOR_PARAM}=${encodeURIComponent(value)}`;
}

/** What a page address says about a return from openfeed, or null when it says nothing. */
export function readFeedReturn(search: string): { target: FeedFor | null; connected: boolean; error: string | null } | null {
  const q = new URLSearchParams(search);
  if (!RETURN_PARAMS.some((p) => q.has(p))) return null;
  const value = q.get(FEED_FOR_PARAM);
  const target: FeedFor | null = value === 'new-cash' || value === 'new-credit' ? { mode: 'add', kind: value === 'new-cash' ? 'cash' : 'credit' }
    : value !== null && ACCOUNT_ID.test(value) && !value.startsWith('new-') ? { mode: 'edit', id: value } : null;
  return { target, connected: q.get('bankFeed') === 'connected', error: q.get('bankFeedError') };
}

/** The page address's query without the return's parameters, so a reload does not reopen anything. */
export function withoutFeedReturn(search: string): string {
  const q = new URLSearchParams(search);
  for (const p of RETURN_PARAMS) q.delete(p);
  const rest = q.toString();
  return rest ? `?${rest}` : '';
}

const MONTH_SHORT = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'] as const;

/** "today, 8:02 am", "9 Dec, 4:02 pm" or "3 Jan 2025, 12:00 pm", in local time, for a time the server gave. */
export function feedTimeText(iso: string, now: Date): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const h = d.getHours();
  const time = `${h % 12 === 0 ? 12 : h % 12}:${String(d.getMinutes()).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}`;
  const sameYear = d.getFullYear() === now.getFullYear();
  if (sameYear && d.getMonth() === now.getMonth() && d.getDate() === now.getDate()) return `today, ${time}`;
  return `${d.getDate()} ${MONTH_SHORT[d.getMonth()]}${sameYear ? '' : ` ${d.getFullYear()}`}, ${time}`;
}

/** "Since 2 Dec 2026": a day the server gave, in local time. */
export function feedDayText(iso: string): string {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : `${d.getDate()} ${MONTH_SHORT[d.getMonth()]} ${d.getFullYear()}`;
}

/** The Start date box's default: the first of this month. */
export function firstOfMonth(today: Date): IsoDate {
  return toIso(new Date(today.getFullYear(), today.getMonth(), 1));
}
