import { afterEach, describe, expect, it } from 'vitest';
import { INSTALLING_KEY, installFailed, readInstall, resetUpdateInstall, settleAfterLoad, startInstalling } from './updateInstall';

// Install (docs/SPEC.md 4.36): the version being installed is carried across the page's reload in session storage, under one
// key, and nothing else is stored. In memory: the screen while installing, and a version that did not install.
afterEach(() => { resetUpdateInstall(); sessionStorage.clear(); });

describe('the install state', () => {
  it('starts with nothing installing, nothing failed and nothing stored', () => {
    expect(readInstall()).toEqual({ installing: null, failed: null });
    expect(sessionStorage.length).toBe(0);
  });

  it('remembers the version being installed under its one key, and shows the screen for it', () => {
    startInstalling('1.0.1');
    expect(readInstall()).toEqual({ installing: '1.0.1', failed: null });
    expect(sessionStorage.getItem(INSTALLING_KEY)).toBe('1.0.1');
    expect(sessionStorage.length).toBe(1);
  });

  it('closes the screen and says the version did not install when the old version comes back, forgetting the key', () => {
    startInstalling('1.0.1');
    installFailed();
    expect(readInstall()).toEqual({ installing: null, failed: '1.0.1' });
    expect(sessionStorage.length).toBe(0);
  });

  it('after a reload on the new version, says it is updated once and forgets the key', () => {
    sessionStorage.setItem(INSTALLING_KEY, '1.0.1');
    expect(settleAfterLoad('1.0.1')).toBe('updated');
    expect(sessionStorage.length).toBe(0);
    expect(settleAfterLoad('1.0.1')).toBeNull();
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  it('after a reload on any other version, says the version did not install', () => {
    sessionStorage.setItem(INSTALLING_KEY, '1.0.1');
    expect(settleAfterLoad('1.0.0')).toBe('failed');
    expect(readInstall()).toEqual({ installing: null, failed: '1.0.1' });
    expect(sessionStorage.length).toBe(0);
  });

  it('says nothing after a load with nothing stored', () => {
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  it('a fresh install clears a version that did not install before', () => {
    startInstalling('1.0.1');
    installFailed();
    startInstalling('1.0.1');
    expect(readInstall()).toEqual({ installing: '1.0.1', failed: null });
  });

  it('settles only once per page load, and never while this page is installing', () => {
    startInstalling('1.0.1');
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(readInstall()).toEqual({ installing: '1.0.1', failed: null });
    expect(sessionStorage.getItem(INSTALLING_KEY)).toBe('1.0.1');
  });
});
