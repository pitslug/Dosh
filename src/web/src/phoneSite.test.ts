import { describe, expect, it } from 'vitest';
import { PHONE_SITE_KEY, chooseFullSite, choosePhoneVersion, choseFullSite, type ChoiceStorage } from './phoneSite';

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

describe('the full-site choice', () => {
  it('is no choice until Full site is pressed', () => {
    expect(choseFullSite(memory())).toBe(false);
  });

  it('is kept under one key with the value full', () => {
    const s = memory();
    chooseFullSite(s);
    expect([...s.kept]).toEqual([[PHONE_SITE_KEY, 'full']]);
    expect(choseFullSite(s)).toBe(true);
  });

  it('is forgotten by Phone version', () => {
    const s = memory();
    chooseFullSite(s);
    choosePhoneVersion(s);
    expect(s.kept.size).toBe(0);
    expect(choseFullSite(s)).toBe(false);
  });

  it('reads any other value as no choice', () => {
    const s = memory();
    s.setItem(PHONE_SITE_KEY, 'yes');
    expect(choseFullSite(s)).toBe(false);
  });

  it('never throws when the browser keeps nothing', () => {
    expect(choseFullSite(broken)).toBe(false);
    expect(() => chooseFullSite(broken)).not.toThrow();
    expect(() => choosePhoneVersion(broken)).not.toThrow();
  });
});
