import { afterEach, describe, expect, it } from 'vitest';
import { INSTALLING_KEY, installFailed, readInstall, resetUpdateInstall, settleAfterLoad, startInstalling } from './updateInstall';

// Install (docs/SPEC.md 4.36): the version running before Install and the version the tray's answer named are carried across
// the page's reload in session storage, under one key, and nothing else is stored. In memory: the screen while installing,
// and a version that did not install.
afterEach(() => { resetUpdateInstall(); sessionStorage.clear(); });

const stored = () => JSON.parse(sessionStorage.getItem(INSTALLING_KEY) ?? 'null') as unknown;

describe('the install state', () => {
  it('starts with nothing installing, nothing failed and nothing stored', () => {
    expect(readInstall()).toEqual({ installing: null, failed: null });
    expect(sessionStorage.length).toBe(0);
  });

  it('remembers the version before and the version installing under its one key, and shows the screen for them', () => {
    startInstalling('1.0.0', '1.0.1');
    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
    expect(stored()).toEqual({ from: '1.0.0', to: '1.0.1' });
    expect(sessionStorage.length).toBe(1);
  });

  it('closes the screen and says the version did not install when the old version comes back, forgetting the key', () => {
    startInstalling('1.0.0', '1.0.1');
    installFailed();
    expect(readInstall()).toEqual({ installing: null, failed: '1.0.1' });
    expect(sessionStorage.length).toBe(0);
  });

  it('after a reload on the version installed, says so once with it and forgets the key', () => {
    sessionStorage.setItem(INSTALLING_KEY, JSON.stringify({ from: '1.0.0', to: '1.0.1' }));
    expect(settleAfterLoad('1.0.1')).toEqual({ updated: '1.0.1' });
    expect(sessionStorage.length).toBe(0);
    expect(settleAfterLoad('1.0.1')).toBeNull();
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  it('after a reload on any version other than the one before, says it is now that version', () => {
    sessionStorage.setItem(INSTALLING_KEY, JSON.stringify({ from: '1.0.0', to: '1.0.1' }));
    expect(settleAfterLoad('1.0.2')).toEqual({ updated: '1.0.2' });
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  it('after a reload on the version before, resumes the installing screen and keeps the key', () => {
    sessionStorage.setItem(INSTALLING_KEY, JSON.stringify({ from: '1.0.0', to: '1.0.1' }));
    expect(settleAfterLoad('1.0.0')).toBe('resumed');
    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
    expect(stored()).toEqual({ from: '1.0.0', to: '1.0.1' });
  });

  it('forgets a key that is not its record and says nothing', () => {
    sessionStorage.setItem(INSTALLING_KEY, '1.0.1');
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(sessionStorage.length).toBe(0);
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  it('says nothing after a load with nothing stored', () => {
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  it('a fresh install clears a version that did not install before', () => {
    startInstalling('1.0.0', '1.0.1');
    installFailed();
    startInstalling('1.0.0', '1.0.1');
    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
  });

  it('settles only once per page load, and never while this page is installing', () => {
    startInstalling('1.0.0', '1.0.1');
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
    expect(stored()).toEqual({ from: '1.0.0', to: '1.0.1' });
  });
});
