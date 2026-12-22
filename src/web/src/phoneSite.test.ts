import { describe, expect, it } from 'vitest';
import { PHONE_PATH, PHONE_SCREEN_QUERY, PHONE_SITE_KEY, chooseFullSite, choosePhoneVersion, chosenSite, shouldMoveToPhone, type ChoiceStorage } from './phoneSite';

const memory = (): ChoiceStorage & { kept: Map<string, string> } => {
  const kept = new Map<string, string>();
  return {
    kept,
    getItem: (k) => kept.get(k) ?? null,
    setItem: (k, v) => void kept.set(k, v),
    removeItem: (k) => void kept.delete(k),
  };
};
const broken: ChoiceStorage = {
  getItem: () => { throw new Error('storage off'); },
  setItem: () => { throw new Error('storage off'); },
  removeItem: () => { throw new Error('storage off'); },
};

describe('the choice between the phone version and the website', () => {
  it('is no choice until one is made', () => {
    expect(chosenSite(memory())).toBeNull();
  });

  it('is kept under one key: full for the website, phone for the phone version, the last one made', () => {
    const s = memory();
    chooseFullSite(s);
    expect([...s.kept]).toEqual([[PHONE_SITE_KEY, 'full']]);
    expect(chosenSite(s)).toBe('full');
    choosePhoneVersion(s);
    expect([...s.kept]).toEqual([[PHONE_SITE_KEY, 'phone']]);
    expect(chosenSite(s)).toBe('phone');
  });

  it('reads any other value as no choice', () => {
    const s = memory();
    s.setItem(PHONE_SITE_KEY, 'yes');
    expect(chosenSite(s)).toBeNull();
  });

  it('never throws when the browser keeps nothing', () => {
    expect(chosenSite(broken)).toBeNull();
    expect(() => chooseFullSite(broken)).not.toThrow();
    expect(() => choosePhoneVersion(broken)).not.toThrow();
  });
});

describe('moving a phone to the phone version (SPEC 4.44, Getting phones there)', () => {
  const phone = { address: '/', needsSetup: false, phoneVersion: true, phoneScreen: true, chosen: null };

  it('moves a phone that loaded the bare address, to /phone/, judged by a touch screen of phone width', () => {
    expect(shouldMoveToPhone(phone)).toBe(true);
    expect(PHONE_PATH).toBe('/phone/');
    expect(PHONE_SCREEN_QUERY).toBe('(max-width: 760px) and (pointer: coarse)');
  });

  it('moves only from exactly /: no other page, query or fragment', () => {
    for (const address of ['/login', '/login?error=oidc_failed', '/join', '/budget', '/b/x/budget', '/?month=2027-01', '/#top', '', '/phone/']) {
      expect(shouldMoveToPhone({ ...phone, address })).toBe(false);
    }
  });

  it('does not move while the server waits for its first account', () => {
    expect(shouldMoveToPhone({ ...phone, needsSetup: true })).toBe(false);
  });

  it('does not move when the server holds no phone version (the Windows app)', () => {
    expect(shouldMoveToPhone({ ...phone, phoneVersion: false })).toBe(false);
  });

  it('does not move a screen that is not a phone', () => {
    expect(shouldMoveToPhone({ ...phone, phoneScreen: false })).toBe(false);
  });

  it('does not move a browser that chose the full site', () => {
    expect(shouldMoveToPhone({ ...phone, chosen: 'full' })).toBe(false);
  });

  it('moves a browser that chose the phone version, whatever its screen (a tablet, a phone on its side)', () => {
    expect(shouldMoveToPhone({ ...phone, phoneScreen: false, chosen: 'phone' })).toBe(true);
  });

  it('moves a browser that chose the phone version only where any phone would be moved', () => {
    const chose = { ...phone, phoneScreen: false, chosen: 'phone' as const };
    expect(shouldMoveToPhone({ ...chose, address: '/budget' })).toBe(false);
    expect(shouldMoveToPhone({ ...chose, needsSetup: true })).toBe(false);
    expect(shouldMoveToPhone({ ...chose, phoneVersion: false })).toBe(false);
  });
});
