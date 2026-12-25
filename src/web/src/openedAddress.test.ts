import { afterEach, describe, expect, it } from 'vitest';
import { shouldMoveToPhone } from './phoneSite';
import { tidyOpenedAddress } from './openedAddress';
import main from './main.tsx?raw';

// SPEC 4.34, "Pages left behind": the Windows app opens an address no browser has seen, and the page tidies it.
const at = () => window.location.pathname + window.location.search + window.location.hash;
afterEach(() => window.history.replaceState(null, '', '/'));

describe('the address the Windows app opens', () => {
  it('becomes the bare address, with no new entry to go back to', () => {
    window.history.replaceState({ kept: 1 }, '', '/?opened=0123456789abcdef');
    const entries = window.history.length;
    expect(tidyOpenedAddress()).toBe(true);
    expect(at()).toBe('/');
    expect(window.history.length).toBe(entries);
    expect(window.history.state).toEqual({ kept: 1 });
  });

  it('keeps everything else in the address as it was written', () => {
    window.history.replaceState(null, '', '/?a=%20b&opened=1&c=x+y#part');
    tidyOpenedAddress();
    expect(at()).toBe('/?a=%20b&c=x+y#part');
  });

  it('leaves any other address alone', () => {
    for (const address of ['/', '/?reopened=1', '/b/x/accounts?opened=1', '/login?error=not_linked']) {
      window.history.replaceState(null, '', address);
      expect(tidyOpenedAddress()).toBe(false);
      expect(at()).toBe(address);
    }
  });

  it('is tidied before anything reads the address, so what happens from the bare address still does', () => {
    expect(main.indexOf('tidyOpenedAddress()')).toBeGreaterThan(-1);
    expect(main.indexOf('tidyOpenedAddress()')).toBeLessThan(main.indexOf('createRoot(root)'));
    window.history.replaceState(null, '', '/?opened=1');
    tidyOpenedAddress();
    expect(shouldMoveToPhone({ address: at(), needsSetup: false, phoneVersion: true, phoneScreen: true, chosen: null })).toBe(true);
  });
});
