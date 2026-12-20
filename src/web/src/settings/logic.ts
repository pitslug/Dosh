// The Settings page's rules that need no browser: which section a URL opens,
// how people and invites read, and what the invite landing page says. Dates are
// formatted from the server's UTC values; nothing else about them is worked out
// here (SPEC 4.1b).
import type { Budget, BudgetGrant, Invite, UserSummary } from '../api/types';
import { longDate, shortDate } from '../dates';
import { signInErrorText } from '../labels';

export type SettingsSection = 'budget' | 'people' | 'sso' | 'bankfeed';
export const SETTINGS_PATH = '/settings';
export const JOIN_PATH = '/join';

/**
 * The section `?section=` asks for. Settings are the app's: Single sign-on, Budgets (creating and deleting them)
 * and Bank feed are for an administrator only; anything else opens People (a member's "Your account"). A budget's own settings are
 * on its Budget settings page, not here.
 */
export function sectionOf(value: string | null, isAdmin: boolean): SettingsSection {
  if (value === 'sso' && isAdmin) return 'sso';
  if (value === 'budget' && isAdmin) return 'budget';
  if (value === 'bankfeed' && isAdmin) return 'bankfeed';
  return 'people';
}

/** "/settings?section=people", with any extra query values after it (a round trip's return address). */
export function settingsPath(section: SettingsSection, extra: Record<string, string> = {}): string {
  return `${SETTINGS_PATH}?${new URLSearchParams({ section, ...extra }).toString()}`;
}

/** Where the budget menu's New budget goes: Budgets in Settings with the create form open. */
export const NEW_BUDGET_PARAM = 'new';
export const newBudgetPath = (): string => settingsPath('budget', { [NEW_BUDGET_PARAM]: '1' });

/** The settings dialog's old `?settings=<tab>` values, so a round trip started before the change still lands somewhere sensible. */
export function legacySection(value: string | null): SettingsSection | null {
  switch (value) {
    case 'budget': return 'budget';
    case 'me': case 'people': return 'people';
    case 'signin': return 'sso';
    default: return null;
  }
}

const MONTH_SHORT = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'] as const;
const WEEKDAY_LONG = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'] as const;
const MONTH_LONG = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'] as const;

const readDate = (iso: string): Date | null => {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? null : d;
};
const sameDay = (a: Date, b: Date) => a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

/** "9:14 am", in local time. */
export function timeText(d: Date): string {
  const h = d.getHours();
  return `${h % 12 === 0 ? 12 : h % 12}:${String(d.getMinutes()).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}`;
}

/** "Today, 9:14 am", "Yesterday, 9:05 pm", "14 Sep 2026" or "Never", in local time. */
export function lastSignedInText(iso: string | null, now: Date): string {
  const d = iso ? readDate(iso) : null;
  if (!d) return 'Never';
  if (sameDay(d, now)) return `Today, ${timeText(d)}`;
  const yesterday = new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1);
  if (sameDay(d, yesterday)) return `Yesterday, ${timeText(d)}`;
  return `${d.getDate()} ${MONTH_SHORT[d.getMonth()]} ${d.getFullYear()}`;
}

/**
 * "5 Dec 2026" or "Never": the day a person last used the app. The day is the server's, read as written (never through
 * `Date` parsing, which would move it by the browser's time zone); the client compares nothing.
 */
export function lastUsedText(day: string | null): string {
  const m = day ? /^(\d{4})-(\d{2})-(\d{2})$/.exec(day) : null;
  if (!m) return 'Never';
  const [y, mo, d] = [Number(m[1]), Number(m[2]), Number(m[3])];
  // The month's length from UTC arithmetic (day 0 of the next month), so no local time zone takes part.
  if (mo < 1 || mo > 12 || d < 1 || d > new Date(Date.UTC(y, mo, 0)).getUTCDate()) return 'Never';
  return `${d} ${MONTH_SHORT[mo - 1]} ${y}`;
}

/** What a person may do in a budget (SPEC 4.39), as a choice. */
export const ACCESS_TEXT = { none: 'No access', view: 'View only', edit: 'Can edit' } as const;

type Named = Pick<Budget, 'id' | 'name'>;
const accessOf = (given: readonly BudgetGrant[], budgetId: string) => given.find((g) => g.budgetId === budgetId)?.access ?? null;

/** "Household (can edit), Trying things out (view only)", in the list's order; a budget not given is left out. */
export function grantsText(budgets: readonly Named[] | undefined, given: readonly BudgetGrant[]): string {
  return (budgets ?? []).flatMap((b) => { const a = accessOf(given, b.id); return a ? [`${b.name} (${ACCESS_TEXT[a].toLowerCase()})`] : []; }).join(', ');
}

/** Whether two sets give the same access to every budget, whatever their order. */
export const sameGrants = (a: readonly BudgetGrant[], b: readonly BudgetGrant[]): boolean =>
  a.length === b.length && a.every((g) => accessOf(b, g.budgetId) === g.access);

const listed = (names: string[]) => (names.length < 2 ? names.join('') : `${names.slice(0, -1).join(', ')} and ${names[names.length - 1] ?? ''}`);

/**
 * What giving `next` adds to what is stored, for the fresh sign-in it needs: "Morgan will be able to see and change everything in
 * Household, and see everything in Trying things out." Empty when nothing rises. Whether it needs one is the server's to say.
 */
export function gainWords(name: string, budgets: readonly Named[] | undefined, stored: readonly BudgetGrant[], next: readonly BudgetGrant[]): string {
  const rises = (access: 'view' | 'edit') => (budgets ?? []).filter((b) => {
    const now = accessOf(stored, b.id);
    return accessOf(next, b.id) === access && now !== access && now !== 'edit';
  }).map((b) => b.name);
  const edit = rises('edit'), view = rises('view');
  const gains = [edit.length && `see and change everything in ${listed(edit)}`, view.length && `see everything in ${listed(view)}`].filter(Boolean);
  return gains.length ? `${name} will be able to ${gains.join(', and ')}.` : '';
}

/** The status column for an invited person. Whether it has expired is the server's call. */
export function inviteStatusText(inv: Invite): string {
  const d = readDate(inv.expiresAt);
  if (inv.isExpired) return 'Invite expired';
  if (inv.creatorLapsed) return 'Invite no longer works';
  return d ? `Invited, expires ${shortDate(d)}` : 'Invited';
}

/** The line under an invited person's name in the panel. */
export function inviteExpiryLine(inv: Invite): string {
  const d = readDate(inv.expiresAt);
  if (!inv.isExpired && inv.creatorLapsed) return 'Invite link no longer works';
  if (!d) return inv.isExpired ? 'Invite link expired' : 'Invite link not yet used';
  return inv.isExpired ? `Invite link expired on ${longDate(d)}` : `Invite link expires ${WEEKDAY_LONG[d.getDay()]} ${d.getDate()} ${MONTH_LONG[d.getMonth()]}`;
}

/** The link the administrator sends. The token is after #, which a browser never sends to the server. */
export function inviteLink(origin: string, token: string): string {
  return `${origin}${JOIN_PATH}#${token}`;
}

/** The token from the address's fragment, or '' if what is there could not be one (base64url only). */
export function readInviteToken(hash: string): string {
  const v = hash.startsWith('#') ? hash.slice(1) : hash;
  return /^[A-Za-z0-9_-]+$/.test(v) ? v : '';
}

/** Words for a refused single-sign-on join, `/join?error=<code>`. Only known codes get words. */
export function joinErrorText(code: string | null): string {
  const words = signInErrorText(code);
  if (!words) return '';
  return code === 'invite_invalid' ? words : `${words} Open the invite link again to try once more.`;
}

interface WaysIn { passwordEnabled: boolean; oidcEnabled: boolean; oidcLabel: string }

/** "Signs in with a password or Household sign-in", from what the person has and what the server has switched on. */
export function signsInWith(u: Pick<UserSummary, 'isDisabled' | 'hasPassword' | 'hasOidc'>, c: WaysIn): string {
  if (u.isDisabled) return 'Cannot sign in while turned off';
  const ways = [u.hasPassword && c.passwordEnabled && 'a password', u.hasOidc && c.oidcEnabled && c.oidcLabel].filter((w): w is string => !!w);
  return ways.length ? `Signs in with ${ways.join(' or ')}` : 'Has no way to sign in at the moment';
}

/** Whether this person is the only enabled administrator (the server refuses to demote or turn them off). */
export function isLastAdmin(u: UserSummary, users: readonly UserSummary[]): boolean {
  return u.isAdmin && !u.isDisabled && !users.some((x) => x.id !== u.id && x.isAdmin && !x.isDisabled);
}

/** People who could not sign in if password sign-in were turned off: turned on, but not connected to single sign-on. */
export function strandedPeople(users: readonly UserSummary[]): UserSummary[] {
  return users.filter((u) => !u.isDisabled && !u.hasOidc);
}

export type WizardStart = 1 | 2 | 3 | 4 | 'summary' | 'edit';

/**
 * Where the single sign-on section opens. The server keeps no "set-up finished" flag, so once single sign-on is
 * saved the summary shows, except when coming back from a round trip the steps started (`?step=`): confirming it is
 * you before saving (2), connecting your own account (3 if it was refused, else 4), or confirming an edit.
 */
export function wizardStart(s: { configured: boolean; step: string | null; error: boolean; linked: boolean }): WizardStart {
  if (!s.configured) return s.step === '2' ? 2 : 1;
  switch (s.step) {
    case '3': return 3;
    case '4': return s.error || !s.linked ? 3 : 4;
    case 'edit': return 'edit';
    default: return 'summary';
  }
}
