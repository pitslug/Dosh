import { describe, expect, it } from 'vitest';
import type { Invite, UserSummary } from '../api/types';
import {
  inviteExpiryLine, inviteLink, inviteStatusText, isLastAdmin, joinErrorText, lastSignedInText, lastUsedText, legacySection, readInviteToken,
  newBudgetPath, sectionOf, settingsPath, signsInWith, strandedPeople, timeText, wizardStart,
} from './logic';

const at = (y: number, m: number, d: number, h = 0, min = 0) => new Date(y, m - 1, d, h, min);
const user = (over: Partial<UserSummary> = {}): UserSummary => ({
  id: 'u', username: 'u', displayName: 'U', isAdmin: false, isDisabled: false, hasPassword: true, hasOidc: false, lastSignedInAt: null, lastUsedOn: null, budgetIds: [], ...over,
});
const invite = (over: Partial<Invite> = {}): Invite => ({
  id: 'i', displayName: 'Sam', isAdmin: false, createdAt: at(2026, 12, 8).toISOString(), expiresAt: at(2026, 12, 15, 9).toISOString(), isExpired: false, creatorLapsed: false, budgetIds: [], ...over,
});

describe('settings sections', () => {
  it('default to Budget and accept the four known sections', () => {
    expect(sectionOf(null, true)).toBe('people');
    expect(sectionOf('people', false)).toBe('people');
    expect(sectionOf('sso', true)).toBe('sso');
    expect(sectionOf('budget', true)).toBe('budget');
    expect(sectionOf('bankfeed', true)).toBe('bankfeed');
    expect(sectionOf('nonsense', true)).toBe('people');
  });
  it('send a member who asks for single sign-on, Budgets or Bank feed to their own account', () => {
    expect(sectionOf('sso', false)).toBe('people');
    expect(sectionOf('budget', false)).toBe('people');
    expect(sectionOf('bankfeed', false)).toBe('people');
  });
  it('open Budgets with the create form from the budget menu’s New budget', () => {
    expect(newBudgetPath()).toBe('/settings?section=budget&new=1');
  });
  it('build the address a round trip comes back to', () => {
    expect(settingsPath('people')).toBe('/settings?section=people');
    expect(settingsPath('sso', { step: '4' })).toBe('/settings?section=sso&step=4');
  });
  it('map the old settings dialog tabs onto the new sections', () => {
    expect(legacySection('me')).toBe('people');
    expect(legacySection('people')).toBe('people');
    expect(legacySection('signin')).toBe('sso');
    expect(legacySection('budget')).toBe('budget');
    expect(legacySection('x')).toBeNull();
    expect(legacySection(null)).toBeNull();
  });
});

describe('last signed in', () => {
  const now = at(2026, 12, 10, 10, 30);
  it('says Never when they have not signed in', () => {
    expect(lastSignedInText(null, now)).toBe('Never');
  });
  it('gives the time for today and yesterday, and the date before that', () => {
    expect(lastSignedInText(at(2026, 12, 10, 9, 14).toISOString(), now)).toBe('Today, 9:14 am');
    expect(lastSignedInText(at(2026, 12, 9, 21, 5).toISOString(), now)).toBe('Yesterday, 9:05 pm');
    expect(lastSignedInText(at(2026, 9, 14, 8).toISOString(), now)).toBe('14 Sep 2026');
  });
  it('writes noon and midnight the Australian way', () => {
    expect(timeText(at(2026, 1, 1, 0, 0))).toBe('12:00 am');
    expect(timeText(at(2026, 1, 1, 12, 7))).toBe('12:07 pm');
  });
  it('treats an unreadable value as never rather than inventing a date', () => {
    expect(lastSignedInText('not a date', now)).toBe('Never');
  });
});

describe('last used', () => {
  it('says Never when they have not used the app since the day was first kept', () => {
    expect(lastUsedText(null)).toBe('Never');
  });
  it('gives the server’s day as it is, never moved by the browser’s time zone', () => {
    expect(lastUsedText('2026-12-05')).toBe('5 Dec 2026');
    expect(lastUsedText('2027-01-01')).toBe('1 Jan 2027');
    expect(lastUsedText('2028-02-29')).toBe('29 Feb 2028');
    expect(lastUsedText('2026-12-31')).toBe('31 Dec 2026');
  });
  it('treats an unreadable value as never rather than inventing a date', () => {
    expect(lastUsedText('not a date')).toBe('Never');
    expect(lastUsedText('2026-13-01')).toBe('Never');
    expect(lastUsedText('2026-02-31')).toBe('Never');
    expect(lastUsedText('2026-04-31')).toBe('Never');
    expect(lastUsedText('2026-12-00')).toBe('Never');
    expect(lastUsedText('2026-12-05T10:00:00Z')).toBe('Never');
  });
});

describe('invites', () => {
  it('show when they expire, using the server’s word on whether they have', () => {
    expect(inviteStatusText(invite())).toBe('Invited, expires 15 Dec');
    expect(inviteStatusText(invite({ isExpired: true }))).toBe('Invite expired');
    expect(inviteExpiryLine(invite())).toBe('Invite link expires Tuesday 15 December');
    expect(inviteExpiryLine(invite({ isExpired: true }))).toBe('Invite link expired on 15 December 2026');
  });
  it('say so when the link’s maker can no longer invite or made it in an earlier term, by the server’s word, in words true of both', () => {
    expect(inviteStatusText(invite({ creatorLapsed: true }))).toBe('Invite no longer works');
    expect(inviteExpiryLine(invite({ creatorLapsed: true }))).toBe('Invite link no longer works: made by someone who can no longer invite, or in an earlier term as administrator');
    // Expired says expired, whatever else is true.
    expect(inviteStatusText(invite({ creatorLapsed: true, isExpired: true }))).toBe('Invite expired');
  });
  it('put the token after # so it never reaches the server', () => {
    expect(inviteLink('https://budget.example.test', 'abc_DEF-123')).toBe('https://budget.example.test/join#abc_DEF-123');
  });
  it('read a token from the fragment and ignore anything that is not one', () => {
    expect(readInviteToken('#abc_DEF-123')).toBe('abc_DEF-123');
    expect(readInviteToken('abc')).toBe('abc');
    expect(readInviteToken('')).toBe('');
    expect(readInviteToken('#')).toBe('');
    expect(readInviteToken('#a b<script>')).toBe('');
  });
});

describe('join page refusals', () => {
  it('give words for known codes and say to open the link again', () => {
    expect(joinErrorText('invite_username_taken')).toMatch(/choose another username/);
    expect(joinErrorText('invite_username_taken')).toMatch(/open the invite link again/i);
    expect(joinErrorText('oidc_link_in_use')).toMatch(/open the invite link again/i);
  });
  it('do not tell someone with a dead link to open it again', () => {
    expect(joinErrorText('invite_invalid')).toBe('This invite link is not valid. Ask for a new one.');
  });
  it('put nothing on the page for an unknown code', () => {
    expect(joinErrorText('made_up')).toBe('');
    expect(joinErrorText(null)).toBe('');
    expect(joinErrorText('toString')).toBe('');
  });
});

describe('people', () => {
  const config = { passwordEnabled: true, oidcEnabled: true, oidcLabel: 'Household sign-in' };
  it('say how someone signs in, from what is switched on', () => {
    expect(signsInWith(user({ hasOidc: true }), config)).toBe('Signs in with a password or Household sign-in');
    expect(signsInWith(user({ hasOidc: true }), { ...config, passwordEnabled: false })).toBe('Signs in with Household sign-in');
    expect(signsInWith(user({ isDisabled: true }), config)).toBe('Cannot sign in while turned off');
    expect(signsInWith(user({ hasPassword: false }), config)).toBe('Has no way to sign in at the moment');
  });
  it('know the last enabled administrator', () => {
    const a = user({ id: 'a', isAdmin: true }), b = user({ id: 'b', isAdmin: true, isDisabled: true }), c = user({ id: 'c' });
    expect(isLastAdmin(a, [a, b, c])).toBe(true);
    expect(isLastAdmin(a, [a, { ...b, isDisabled: false }, c])).toBe(false);
    expect(isLastAdmin(c, [a, b, c])).toBe(false);
  });
  it('list who would be stranded if passwords were turned off', () => {
    const list = [user({ id: 'a', hasOidc: true }), user({ id: 'b' }), user({ id: 'c', isDisabled: true })];
    expect(strandedPeople(list).map((u) => u.id)).toEqual(['b']);
  });
});

describe('where the single sign-on steps start', () => {
  it('starts at step 1 when nothing is set up, and shows the summary once it is', () => {
    expect(wizardStart({ configured: false, step: null, error: false, linked: false })).toBe(1);
    expect(wizardStart({ configured: true, step: null, error: false, linked: false })).toBe('summary');
  });
  it('comes back from confirming it is you to step 2 with the draft', () => {
    expect(wizardStart({ configured: false, step: '2', error: false, linked: false })).toBe(2);
  });
  it('comes back from connecting to step 4, or to step 3 if the provider refused', () => {
    expect(wizardStart({ configured: true, step: '4', error: false, linked: true })).toBe(4);
    expect(wizardStart({ configured: true, step: '4', error: true, linked: false })).toBe(3);
    expect(wizardStart({ configured: true, step: '3', error: false, linked: false })).toBe(3);
  });
  it('never opens a later step when nothing is saved', () => {
    expect(wizardStart({ configured: false, step: '4', error: false, linked: false })).toBe(1);
    expect(wizardStart({ configured: false, step: '3', error: false, linked: false })).toBe(1);
  });
  it('reopens the edit panel after confirming it is you there', () => {
    expect(wizardStart({ configured: true, step: 'edit', error: false, linked: false })).toBe('edit');
  });
});
