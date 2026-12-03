import { describe, expect, it } from 'vitest';
import { changedFields, changesIssuer, draftOf, formFromSettings, isStaleSettings, settingsRequest, withDraft, type SignInForm } from './signInSettings';
import { ApiError } from '../api/api';
import type { SignInSettings } from '../api/types';

const v = <T,>(value: T, fromEnvironment = false) => ({ value, fromEnvironment });
const settings = (over: Partial<SignInSettings['oidc']> = {}, passwordFromEnv = false): SignInSettings => ({
  passwordEnabled: v(true, passwordFromEnv),
  oidc: {
    issuer: v<string | null>('https://id.example.test'), clientId: v<string | null>('budget'), scopes: v('openid profile email'), label: v('Single sign-on'),
    autoCreate: v(false), secretSet: true, secretFromEnvironment: false, callbackUrl: 'https://budget.example.test/signin-oidc', linkedUsers: 2, ...over,
  },
  keysInDataDir: true, warnings: [], iconUrl: null, version: 4,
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
    expect(withDraft(formFromSettings(s), JSON.stringify({ label: 7, clientSecret: 'x', version: 4 }))).toEqual(formFromSettings(s));
  });
  it('keeps the version it was typed against, so a save after someone else saved meanwhile is refused, never laid over theirs', () => {
    const s = settings();
    const stored = JSON.stringify(draftOf(form(s, { label: 'Kept' })));
    const newer = { ...s, version: 5 };
    expect(withDraft(formFromSettings(newer), stored)).toMatchObject({ label: 'Kept', version: 4 });
  });
  it('ignores a draft that carries no version', () => {
    const s = settings();
    expect(withDraft(formFromSettings(s), JSON.stringify({ label: 'Old draft' }))).toEqual(formFromSettings(s));
  });
});

describe('settingsRequest', () => {
  it('sends the version the form was read with, not the version of settings refreshed underneath it', () => {
    const s = settings();
    const f = form(s, { label: 'Household sign-in' });
    const refreshed = { ...s, version: 9 };
    expect(settingsRequest(f, changedFields(refreshed, f) ?? {})).toEqual({ version: 4, oidc: { label: 'Household sign-in' } });
  });
  it('sends what the form holds and nothing kept from elsewhere', () => {
    const s = settings();
    expect(settingsRequest(formFromSettings(s), { passwordEnabled: false })).toEqual({ version: 4, passwordEnabled: false });
  });
});

describe('isStaleSettings', () => {
  it('knows the 409 for settings changed by someone else by its code, and only that one', () => {
    const words = 'The sign-in settings were changed by someone else while you were editing them. Reload and try again.';
    expect(isStaleSettings(new ApiError(409, words, null, 'settings_changed'))).toBe(true);
    expect(isStaleSettings(new ApiError(409, words))).toBe(false);
    expect(isStaleSettings(new ApiError(409, 'Password sign-in cannot be turned off until single sign-on is set up.'))).toBe(false);
    expect(isStaleSettings(new ApiError(400, 'Reload and try again.', null, 'settings_changed'))).toBe(false);
  });
});
