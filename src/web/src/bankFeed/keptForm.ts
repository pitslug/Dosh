// What a person typed in the account dialog, kept while the browser is away at openfeed (docs/SPEC.md 4.18, "Web client"):
// Connect leaves the page, so without this it would be lost. Written only at the moment of leaving, one copy per budget in
// this tab's session storage; read only by the page a return from openfeed opens, and dropped by the first budget page to
// open, whatever brought the person there. Only the fields that were changed, never a bank account, a token or an address.
import { ACCOUNT_KIND_OPTIONS, LOAN_FREQUENCY_LABEL } from '../labels';
import type { ChangedForm } from '../shell/accountForm';
import { feedForValue, type FeedFor } from './logic';

const PREFIX = 'account-form:';
/** Raised when a field changes its meaning: a copy of another version is ignored. */
const VERSION = 1;
const KEPT_FOR_MS = 60 * 60_000;

/**
 * The form's changed fields, and the Bank feed box's two start dates where they were changed: a new feed's, and a linked
 * account's own, whose feed can stop working (a Sync now, a refresh) after its date was changed and before Reconnect.
 */
export interface KeptForm { form: ChangedForm; feedStart?: string; ownStart?: string }

function storage(): Storage | null {
  try { return window.sessionStorage; } catch { return null; }
}

const text = (v: unknown) => typeof v === 'string';
/** A date box's value: a day, or empty. */
const day = (v: unknown) => typeof v === 'string' && /^(\d{4,6}-\d{2}-\d{2})?$/.test(v);
const has = (o: object, k: string) => Object.prototype.hasOwnProperty.call(o, k);
const FIELDS: { [K in keyof ChangedForm]-?: (v: unknown) => boolean } = {
  name: text, kind: (v) => ACCOUNT_KIND_OPTIONS.some((k) => k.value === v), amount: text, asAt: day, inCredit: (v) => typeof v === 'boolean',
  rate: text, repay: text, every: (v) => typeof v === 'string' && has(LOAN_FREQUENCY_LABEL, v), nextDue: day, offset: text,
};
const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);
const isChangedForm = (v: unknown): v is ChangedForm =>
  isObject(v) && Object.entries(v).every(([k, value]) => has(FIELDS, k) && FIELDS[k as keyof ChangedForm](value));
const isDayOrAbsent = (v: unknown): v is string | undefined => v === undefined || day(v);

/** Removes every kept copy, whichever budget it was for. */
export function dropKeptForms(): void {
  try {
    const s = storage();
    if (!s) return;
    const all = Array.from({ length: s.length }, (_, i) => s.key(i));
    for (const key of all) if (key?.startsWith(PREFIX)) s.removeItem(key);
  } catch { /* storage refused */ }
}

/** Keeps what was typed for the dialog the return will reopen. Where the browser refuses, it is lost, as before this existed. */
export function keepForm(budgetId: string, target: FeedFor, kept: KeptForm, at = Date.now()): void {
  dropKeptForms();
  try { storage()?.setItem(PREFIX + budgetId, JSON.stringify({ v: VERSION, target: feedForValue(target), savedAt: at, ...kept })); } catch { /* storage refused */ }
}

/**
 * What was kept for this budget and for the dialog the return names, or null: none, another dialog's, more than an hour old,
 * or anything in it not what the form holds. It changes nothing, so the page that reads it drops it (`dropKeptForms`).
 */
export function keptForm(budgetId: string, target: FeedFor | null, now = Date.now()): KeptForm | null {
  if (!target) return null;
  let stored: unknown;
  try { stored = JSON.parse(storage()?.getItem(PREFIX + budgetId) ?? 'null'); } catch { return null; }
  if (!isObject(stored) || stored.v !== VERSION || stored.target !== feedForValue(target) || typeof stored.savedAt !== 'number') return null;
  const age = now - stored.savedAt;
  const { form, feedStart, ownStart } = stored;
  if (age < 0 || age > KEPT_FOR_MS || !isChangedForm(form) || !isDayOrAbsent(feedStart) || !isDayOrAbsent(ownStart)) return null;
  return { form, ...(feedStart !== undefined ? { feedStart } : {}), ...(ownStart !== undefined ? { ownStart } : {}) };
}
