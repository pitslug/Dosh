import { afterEach, describe, expect, it } from 'vitest';
import { INSTALLING_KEY, openedByTray, readInstall, resetUpdateInstall, settleAfterLoad, startInstalling, storageChanged } from './updateInstall';
import main from '../main.tsx?raw';

// Install (docs/SPEC.md 4.36): the page that asked stops, and the tab the tray opens says how it went. The one local storage
// key carries the versions of Install's answer between them, and its going tells the old tab that the new one is open.
afterEach(() => { resetUpdateInstall(); localStorage.clear(); document.body.innerHTML = ''; });

const asked = { from: '1.0.0', to: '1.0.1' };
const stored = () => JSON.parse(localStorage.getItem(INSTALLING_KEY) ?? 'null') as unknown;
const gone = (key: string | null = INSTALLING_KEY, newValue: string | null = null) => new StorageEvent('storage', { key, newValue });

describe('the page that asked for an update', () => {
  it('starts with nothing asked for and nothing stored', () => {
    expect(readInstall()).toEqual({ installing: null, failed: null });
    expect(localStorage.length).toBe(0);
  });

  it('keeps the two versions of the answer, and only them, for the new tab', () => {
    startInstalling(asked, 'Dosh');
    expect(readInstall()).toEqual({ installing: { to: '1.0.1', app: 'Dosh', opened: false }, failed: null });
    expect(stored()).toEqual(asked);
    expect(localStorage.length).toBe(1);
  });

  it('leaves the box the person was in before it stops, so one that saves on leaving sends it', () => {
    const box = document.body.appendChild(document.createElement('input'));
    let stoppedAtLeave: boolean | null = null;
    box.addEventListener('blur', () => { stoppedAtLeave = readInstall().installing !== null; });
    box.focus();
    startInstalling(asked, 'Dosh');
    expect(stoppedAtLeave).toBe(false);
  });

  it('hears that the app is open when another tab takes the key away, and from nothing else', () => {
    storageChanged(gone());
    expect(readInstall().installing).toBeNull();
    startInstalling(asked, 'Dosh');
    storageChanged(gone('accounts-panel-width'));
    storageChanged(gone(INSTALLING_KEY, '{}'));
    storageChanged(gone(null));
    expect(readInstall().installing?.opened).toBe(false);
    storageChanged(gone());
    expect(readInstall().installing?.opened).toBe(true);
  });

  it('stops all the same when the browser refuses storage', () => {
    const real = Object.getOwnPropertyDescriptor(window, 'localStorage');
    Object.defineProperty(window, 'localStorage', { configurable: true, get() { throw new Error('refused'); } });
    try {
      startInstalling(asked, 'Dosh');
      openedByTray();
      expect(readInstall().installing?.to).toBe('1.0.1');
    } finally {
      if (real) Object.defineProperty(window, 'localStorage', real);
    }
  });
});

describe('the tab the tray opens', () => {
  const opens = () => { localStorage.setItem(INSTALLING_KEY, JSON.stringify(asked)); openedByTray(); };

  it('takes the key away at once, and says once which version it is now', () => {
    opens();
    expect(localStorage.length).toBe(0);
    expect(settleAfterLoad('1.0.1')).toBe('1.0.1');
    expect(settleAfterLoad('1.0.1')).toBeNull();
  });

  it('takes any version but the one before as installed', () => {
    opens();
    expect(settleAfterLoad('1.0.2')).toBe('1.0.2');
    expect(readInstall().failed).toBeNull();
  });

  it('back on the version before, the one asked for did not install', () => {
    opens();
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(readInstall()).toEqual({ installing: null, failed: '1.0.1' });
  });

  it('says nothing with nothing asked for, or a record it cannot read', () => {
    openedByTray();
    expect(settleAfterLoad('1.0.1')).toBeNull();
    for (const record of ['not json', 'null', '3', '{"from":"1.0.0"}', '{"from":1,"to":"1.0.1"}']) {
      localStorage.setItem(INSTALLING_KEY, record);
      openedByTray();
      expect(settleAfterLoad('1.0.1')).toBeNull();
      expect(localStorage.length).toBe(0);
    }
  });

  it('is the only page that settles it: one opened any other way leaves the key for it', () => {
    localStorage.setItem(INSTALLING_KEY, JSON.stringify(asked));
    expect(settleAfterLoad('1.0.0')).toBeNull();
    expect(stored()).toEqual(asked);
    expect(main).toContain('if (tidyOpenedAddress()) openedByTray();');
  });
});
