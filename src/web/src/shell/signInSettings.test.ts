import { describe, expect, it } from 'vitest';
import { changedFields, changesIssuer, draftOf, formFromSettings, isStaleSettings, withDraft, type SignInForm } from './signInSettings';
import { ApiError } from '../api/api';
import type { SignInSettings } from '../api/types';

const v = <T,>(value: T, fromEnvironment = false) => ({ value, fromEnvironment });
const settings = (over: Partial<SignInSettings['oidc']> = {}, passwordFromEnv = false): SignInSettings => ({
  passwordEnabled: v(true, passwordFromEnv),
  oidc: {
    issuer: v<string | null>('https://id.example.test'), clientId: v<string | null>('budget'), scopes: v('openid profile email'), label: v('Single sign-on'),
    autoCreate: v(false), secretSet: true, secretFromEnvironment: false, callbackUrl: 'https://budget.example.test/signin-oidc', linkedUsers: 2, ...over,
  },
  keysInDataDir: true, warnings: [], iconUrl: null,
});
const form = (s: SignInSettings, over: Partial<SignInForm>): SignInForm => ({ ...formFromSettings(s), ...over });

describe('changedFields', () => {
  it('sends nothing when nothing changed', () => {
    const s = settings();
    expect(changedFields(s, formFromSettings(s))).toBeNull();
  });
  it('sends only what changed', () => {
    const s = settings();
    expect(changedFields(s, form(s, { label: 'Household sign-in', autoCreate: true }))).toEqual({ oidc: { label: 'Household sign-in', autoCreate: true } });
    expect(changedFields(s, form(s, { passwordEnabled: false }))).toEqual({ passwordEnabled: false });
  });
  it('never sends a field the server environment fixed', () => {
    const s = settings({ issuer: v<string | null>('https://id.example.test', true), secretFromEnvironment: true }, true);
    expect(changedFields(s, form(s, { issuer: 'https://other.example.test', passwordEnabled: false, clientSecret: 'shh' }))).toBeNull();
  });
  it('sends a typed secret as typed, and clears a saved one only when asked', () => {
    const s = settings();
    expect(changedFields(s, form(s, { clientSecret: ' with spaces ' }))).toEqual({ oidc: { clientSecret: ' with spaces ' } });
    expect(changedFields(s, form(s, { clearSecret: true }))).toEqual({ oidc: { clientSecret: null } });
    expect(changedFields(settings({ secretSet: false }), form(settings({ secretSet: false }), { clearSecret: true }))).toBeNull();
  });
  it('turns a blank field into a clear', () => {
    const s = settings();
    expect(changedFields(s, form(s, { clientId: '  ' }))).toEqual({ oidc: { clientId: null } });
  });
  it('knows when the issuer changes', () => {
    const s = settings();
    expect(changesIssuer(changedFields(s, form(s, { issuer: 'https://new.example.test' })))).toBe(true);
    expect(changesIssuer(changedFields(s, form(s, { label: 'x' })))).toBe(false);
  });
});

describe('the draft kept across the single-sign-on round trip', () => {
  it('never holds the secret', () => {
    const s = settings();
    const stored = JSON.stringify(draftOf(form(s, { clientSecret: 'do-not-keep', label: 'Kept' })));
    expect(stored).not.toContain('do-not-keep');
    expect(withDraft(formFromSettings(s), stored)).toMatchObject({ label: 'Kept', clientSecret: '' });
  });
  it('ignores a damaged draft', () => {
    const s = settings();
    expect(withDraft(formFromSettings(s), '{not json')).toEqual(formFromSettings(s));
    expect(withDraft(formFromSettings(s), JSON.stringify({ label: 7, clientSecret: 'x' }))).toEqual(formFromSettings(s));
  });
});

describe('isStaleSettings', () => {
  it('knows the 409 for settings changed by someone else, and only that one', () => {
    expect(isStaleSettings(new ApiError(409, 'The sign-in settings were changed by someone else while you were editing them. Reload and try again.'))).toBe(true);
    expect(isStaleSettings(new ApiError(409, 'Password sign-in cannot be turned off until single sign-on is set up.'))).toBe(false);
    expect(isStaleSettings(new ApiError(400, 'Reload and try again.'))).toBe(false);
  });
});
