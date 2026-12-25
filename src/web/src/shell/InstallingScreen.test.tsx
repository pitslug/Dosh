import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, render, screen } from '@testing-library/react';
import { INSTALLING_KEY, resetUpdateInstall, startInstalling } from './updateInstall';
import { SLOW_MS, UntilInstalling } from './InstallingScreen';
import { thisTab } from './thisTab';
import main from '../main.tsx?raw';

// SPEC 4.36 (owner, 26 December 2026): the page that asked for an update stops and shows only this; the tray opens the app in a
// new tab, and this one closes itself where the browser allows.
const close = vi.fn();
const realClose = thisTab.close;
beforeEach(() => { thisTab.close = close; });
afterEach(() => { cleanup(); thisTab.close = realClose; close.mockReset(); resetUpdateInstall(); localStorage.clear(); vi.useRealTimers(); });

const install = () => act(() => { startInstalling({ from: '1.0.0', to: '1.0.1' }, 'Dosh'); });
const newTab = () => act(() => { window.dispatchEvent(new StorageEvent('storage', { key: INSTALLING_KEY, newValue: null })); });
const line = () => screen.getByRole('status').textContent;

describe('the page that asked for an update', () => {
  it('shows the app until then, and after it only the installing screen, with the focus on its heading', () => {
    render(<UntilInstalling><p>The budget</p></UntilInstalling>);
    expect(screen.getByText('The budget')).toBeTruthy();
    install();
    expect(screen.queryByText('The budget')).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Updating to 1.0.1' }));
    expect(line()).toBe('Dosh will open in a new tab. You can close this one.');
    expect(screen.getByText('Your budget is copied before the new version opens it.')).toBeTruthy();
    expect(close).not.toHaveBeenCalled();
  });

  it('has nothing in it that a browser would ask an address for', () => {
    const { container } = render(<UntilInstalling><p>The budget</p></UntilInstalling>);
    install();
    for (const shown of [container.innerHTML, (newTab(), container.innerHTML)]) expect(shown).not.toMatch(/src=|href=|url\(|<img|<use/);
  });

  it('closes itself when the new tab opens, and says it can be closed where the browser keeps it', () => {
    render(<UntilInstalling><p>The budget</p></UntilInstalling>);
    install();
    newTab();
    expect(close).toHaveBeenCalledOnce();
    expect(line()).toBe('Dosh is open in a new tab. You can close this one.');
    expect(screen.queryByText('Your budget is copied before the new version opens it.')).toBeNull();
  });

  it('says how to open the app after three minutes with no new tab, and not once it has opened', () => {
    vi.useFakeTimers();
    render(<UntilInstalling><p>The budget</p></UntilInstalling>);
    install();
    const slow = 'If Dosh has not opened, open it from the Start menu.';
    act(() => { vi.advanceTimersByTime(SLOW_MS - 1); });
    expect(screen.queryByText(slow)).toBeNull();
    act(() => { vi.advanceTimersByTime(1); });
    expect(screen.getByText(slow)).toBeTruthy();
    newTab();
    expect(screen.queryByText(slow)).toBeNull();
  });

  it('holds the whole app, so nothing of it is left once it stops', () => {
    expect(main).toMatch(/<StrictMode>\s*<UntilInstalling>[\s\S]*<QueryClientProvider[\s\S]*<App \/>[\s\S]*<\/UntilInstalling>\s*<\/StrictMode>/);
  });
});
