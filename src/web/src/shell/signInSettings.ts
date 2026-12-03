// The "Signing in" form: what was typed, read into the smallest PUT /auth/settings
// body. Pure, so the rules are tested without a browser. Nothing here ever keeps
// the client secret or a password beyond the form itself.
import { ApiError } from '../api/api';
import type { SignInSettings, SignInSettingsUpdate } from '../api/types';

/** The form's fields. `clientSecret` is write-only: empty means "leave it". */
export interface SignInForm {
  passwordEnabled: boolean;
  issuer: string;
  clientId: string;
  scopes: string;
  label: string;
  autoCreate: boolean;
  clientSecret: string;
  /** Remove the saved secret. */
  clearSecret: boolean;
  /**
   * The settings version the form was filled from. It travels with what was typed and is what the save sends, so a
   * refresh landing underneath an open form never lets the form save over someone else's change.
   */
  version: number;
}

/** A change to the settings, before the version is added: only the fields being changed. */
export type SignInSettingsChange = Omit<SignInSettingsUpdate, 'version'>;

export function formFromSettings(s: SignInSettings): SignInForm {
  return {
    passwordEnabled: s.passwordEnabled.value, issuer: s.oidc.issuer.value ?? '', clientId: s.oidc.clientId.value ?? '',
    scopes: s.oidc.scopes.value, label: s.oidc.label.value, autoCreate: s.oidc.autoCreate.value, clientSecret: '', clearSecret: false,
    version: s.version,
  };
}

const text = (v: string): string | null => (v.trim() ? v.trim() : null);

/**
 * Only the fields that changed and are not fixed by the server's environment.
 * Returns null when nothing changed. A blank text field clears it (the server
 * falls back to the default).
 */
export function changedFields(s: SignInSettings, f: SignInForm): SignInSettingsChange | null {
  const body: SignInSettingsChange = {};
  const oidc: NonNullable<SignInSettingsChange['oidc']> = {};
  if (!s.passwordEnabled.fromEnvironment && f.passwordEnabled !== s.passwordEnabled.value) body.passwordEnabled = f.passwordEnabled;
  const o = s.oidc;
  if (!o.issuer.fromEnvironment && text(f.issuer) !== (o.issuer.value ?? null)) oidc.issuer = text(f.issuer);
  if (!o.clientId.fromEnvironment && text(f.clientId) !== (o.clientId.value ?? null)) oidc.clientId = text(f.clientId);
  if (!o.scopes.fromEnvironment && f.scopes.trim() !== o.scopes.value) oidc.scopes = text(f.scopes);
  if (!o.label.fromEnvironment && f.label.trim() !== o.label.value) oidc.label = text(f.label);
  if (!o.autoCreate.fromEnvironment && f.autoCreate !== o.autoCreate.value) oidc.autoCreate = f.autoCreate;
  if (!o.secretFromEnvironment) {
    // The secret is sent as typed, never trimmed; clearing only when one is saved.
    if (f.clientSecret) oidc.clientSecret = f.clientSecret;
    else if (f.clearSecret && o.secretSet) oidc.clientSecret = null;
  }
  if (Object.keys(oidc).length) body.oidc = oidc;
  return Object.keys(body).length ? body : null;
}

/** The PUT body for a change made in a form: the change with the version the form was filled from, never another. */
export const settingsRequest = (f: SignInForm, change: SignInSettingsChange): SignInSettingsUpdate => ({ version: f.version, ...change });

/** Whether the body changes the issuer, which stops every existing connection working. */
export const changesIssuer = (body: SignInSettingsChange | null): boolean => body?.oidc !== undefined && 'issuer' in body.oidc;

/** What may be kept in session storage across the single-sign-on round trip: never the secret. */
export type SignInDraft = Omit<SignInForm, 'clientSecret'>;

export const DRAFT_KEY = 'signin-settings-draft';

export function draftOf(f: SignInForm): SignInDraft {
  const { clientSecret: _secret, ...rest } = f;
  void _secret;
  return rest;
}

/**
 * A stored draft laid over the server's values, if it is well formed; otherwise the server's values. The draft keeps
 * the version it was typed against: if someone else saved during the round trip, its save is refused and the form
 * reloads, rather than laying the draft over their change. A draft with no whole version is ignored.
 */
export function withDraft(base: SignInForm, stored: string | null): SignInForm {
  if (!stored) return base;
  try {
    const d = JSON.parse(stored) as Partial<SignInDraft>;
    if (typeof d.version !== 'number' || !Number.isInteger(d.version) || d.version < 0) return base;
    const bool = (v: unknown, fallback: boolean) => (typeof v === 'boolean' ? v : fallback);
    const str = (v: unknown, fallback: string) => (typeof v === 'string' ? v : fallback);
    return {
      passwordEnabled: bool(d.passwordEnabled, base.passwordEnabled), issuer: str(d.issuer, base.issuer), clientId: str(d.clientId, base.clientId),
      scopes: str(d.scopes, base.scopes), label: str(d.label, base.label), autoCreate: bool(d.autoCreate, base.autoCreate),
      clearSecret: bool(d.clearSecret, base.clearSecret), clientSecret: '', version: d.version,
    };
  } catch {
    return base;
  }
}

/** The problem code of the server's 409 when someone else saved the settings after this form loaded them. */
export const SETTINGS_CHANGED = 'settings_changed';

/** That 409. Other 409s are about the change itself, and keep what was typed. */
export const isStaleSettings = (e: unknown): e is ApiError => e instanceof ApiError && e.status === 409 && e.code === SETTINGS_CHANGED;
