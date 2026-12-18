import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, render, screen } from '@testing-library/react';
import type { Api } from '../api/api';
import { ApiError } from '../api/api';

// The installing screen (docs/SPEC.md 4.36) ticks its steps only as the page sees them: Closing until /api/health stops
// answering, Installing while it does not, Opening once it answers with the new version, then the page reloads. Every read is
// held here until the test answers it, and the clock is the test's.
type Held<T> = { resolve: (v: T) => void; reject: (e: unknown) => void };
const reads = vi.hoisted(() => ({
  health: [] as Held<boolean>[],
  version: [] as Held<{ version: string }>[],
}));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = {
    serverAnswers: () => new Promise<boolean>((resolve, reject) => { reads.health.push({ resolve, reject }); }),
    pollVersion: () => new Promise<{ version: string }>((resolve, reject) => { reads.version.push({ resolve, reject }); }),
  } as unknown as Api;
  return { ...real, useFixtures: false, api };
});

const { InstallingScreen, POLL_MS, OPEN_MS, SLOW_MS, READ_MS, CLOSING_MS } = await import('./InstallingScreen');
const { pageReload } = await import('./pageReload');
const { readInstall, resetUpdateInstall, startInstalling } = await import('./updateInstall');

let reloads = 0;
beforeEach(() => {
  vi.useFakeTimers();
  reads.health.length = 0;
  reads.version.length = 0;
  reloads = 0;
  vi.spyOn(pageReload, 'now').mockImplementation(() => { reloads++; });
  startInstalling('1.0.0', '1.0.1');
});
afterEach(async () => {
  await act(async () => { await vi.runOnlyPendingTimersAsync(); });
  cleanup();
  vi.useRealTimers();
  vi.restoreAllMocks();
  resetUpdateInstall();
  sessionStorage.clear();
});

const showScreen = () => render(<div id="app"><p>The page behind</p></div>).container && render(<InstallingScreen from="1.0.0" target="1.0.1" appName="Household Budget" />);
const step = (name: RegExp) => screen.getByText(name).closest('li') as HTMLElement;
const current = () => document.querySelector('[aria-current="step"]')?.textContent;
/** The next poll comes due. */
const tick = async (ms = POLL_MS) => { await act(async () => { await vi.advanceTimersByTimeAsync(ms); }); };
const answerHealth = async (up: boolean) => { await act(async () => { reads.health.shift()?.resolve(up); await Promise.resolve(); }); };
const answerVersion = async (v: string) => { await act(async () => { reads.version.shift()?.resolve({ version: v }); await Promise.resolve(); }); };

describe('the installing screen', () => {
  it('is a modal dialog named for the version, with the focus in it, its steps a polite live list and the line about the copy', async () => {
    showScreen();
    const dialog = screen.getByRole('dialog', { name: 'Updating to 1.0.1' });
    expect(dialog.getAttribute('aria-modal')).toBe('true');
    expect(dialog.contains(document.activeElement)).toBe(true);
    const list = dialog.querySelector('ol.us-steps') as HTMLElement;
    expect(list.getAttribute('aria-live')).toBe('polite');
    expect([...list.querySelectorAll('li')].map((li) => li.textContent)).toEqual(['Closing Household Budget', 'Installing 1.0.1', 'Opening your budget']);
    expect(current()).toBe('Closing Household Budget');
    expect(screen.getByText('Your budget is copied before the new version opens it.')).toBeTruthy();
    expect(screen.queryByText(/taking longer than usual/)).toBeNull();
    expect(document.getElementById('app')?.hasAttribute('inert')).toBe(true);
  });

  it('stays on Closing while the old version still answers, for up to 30 seconds', async () => {
    showScreen();
    await tick(0);
    await answerHealth(true);
    await answerVersion('1.0.0');
    await tick();
    await answerHealth(true);
    await answerVersion('1.0.0');

    expect(current()).toBe('Closing Household Budget');
    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
    expect(reloads).toBe(0);
  });

  // The tray took the request but never stopped the server (it dropped it after a check found nothing): the page says so
  // rather than wait for ever.
  it('says the version did not install when the old version still answers 30 seconds after Install', async () => {
    showScreen();
    await tick(0);
    for (let waited = 0; waited < CLOSING_MS; waited += POLL_MS) {
      await answerHealth(true);
      await answerVersion('1.0.0');
      await tick();
    }
    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
    await answerHealth(true);
    await answerVersion('1.0.0');

    expect(readInstall()).toEqual({ installing: null, failed: '1.0.1' });
    expect(reloads).toBe(0);
  });

  it('ticks Closing and shows Installing once the server stops answering', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);

    expect(current()).toBe('Installing 1.0.1');
    expect(step(/^Closing/).className).toBe('done');
    expect(step(/^Opening/).className).toBe('later');
  });

  it('shows Opening once the new version answers, then reloads the page', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick();
    await answerHealth(true);
    await answerVersion('1.0.1');

    expect(current()).toBe('Opening your budget');
    expect(step(/^Installing/).className).toBe('done');
    expect(reloads).toBe(0);
    await tick(OPEN_MS);
    expect(reloads).toBe(1);
    // Nothing more is read once the new version has answered.
    await tick(POLL_MS * 5);
    expect(reads.health).toHaveLength(0);
  });

  it('opens straight away when the new version answers before the page saw the server go', async () => {
    showScreen();
    await tick(0);
    await answerHealth(true);
    await answerVersion('1.0.1');

    expect(current()).toBe('Opening your budget');
    await tick(OPEN_MS);
    expect(reloads).toBe(1);
  });

  // A server back on any version newer than the one before Install has installed (owner, 19 December 2026).
  it('opens when the server comes back on a newer version than the one asked for', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick();
    await answerHealth(true);
    await answerVersion('1.0.2');

    expect(current()).toBe('Opening your budget');
    await tick(OPEN_MS);
    expect(reloads).toBe(1);
  });

  it('says the version did not install when the server comes back on the old one', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick();
    await answerHealth(true);
    await answerVersion('1.0.0');

    expect(readInstall()).toEqual({ installing: null, failed: '1.0.1' });
    expect(reloads).toBe(0);
  });

  it('reloads when the version read says the session has gone, so the page can sign in again', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick();
    await answerHealth(true);
    await act(async () => { reads.version.shift()?.reject(new ApiError(401, 'Your session has ended. Sign in again.')); await Promise.resolve(); });

    expect(reloads).toBe(1);
  });

  it('keeps reading when the version read fails another way', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick();
    await answerHealth(true);
    await act(async () => { reads.version.shift()?.reject(new ApiError(502, 'The server answered 502.')); await Promise.resolve(); });
    await tick();

    expect(reads.health).toHaveLength(1);
    expect(reloads).toBe(0);
  });

  it('starts no second read while one is on its way within its deadline', async () => {
    showScreen();
    await tick(0);
    await tick(READ_MS - 1);

    expect(reads.health).toHaveLength(1);
  });

  it('counts a health read with no answer by its deadline as the server not answering, and reads again', async () => {
    showScreen();
    await tick(0);
    await tick(READ_MS);

    expect(current()).toBe('Installing 1.0.1');
    await tick();
    expect(reads.health).toHaveLength(2);
  });

  it('keeps reading when a version read has no answer by its deadline', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick();
    await answerHealth(true);
    await tick(READ_MS);
    await tick();

    expect(readInstall()).toEqual({ installing: { from: '1.0.0', to: '1.0.1' }, failed: null });
    expect(reads.health.length).toBeGreaterThan(0);
  });

  it('after three minutes Installing, says the app has not come back and how to start it, in words true either way', async () => {
    showScreen();
    await tick(0);
    await answerHealth(false);
    await tick(SLOW_MS - 1);
    expect(screen.queryByText(/has not come back yet/)).toBeNull();
    await tick(1);

    expect(current()).toBe('Installing 1.0.1');
    expect(screen.getByText('Household Budget has not come back yet. If it does not, start it from the Start menu; this page carries on when it answers.')).toBeTruthy();
  });

  it('says nothing about coming back while the server has not yet been seen gone', async () => {
    showScreen();
    await tick(0);
    // The server answers, but every version read misses its deadline, so the page never learns it is the old version.
    for (let waited = 0; waited <= SLOW_MS; waited += READ_MS + POLL_MS) {
      await answerHealth(true);
      await tick(READ_MS);
      await tick();
    }

    expect(current()).toBe('Closing Household Budget');
    expect(screen.queryByText(/has not come back yet/)).toBeNull();
  });

  it('stops reading when it is closed, and gives the page back', async () => {
    const view = showScreen();
    await tick(0);
    view.unmount();
    await answerHealth(false);
    await tick(POLL_MS * 5);

    expect(reads.health).toHaveLength(0);
    expect(document.getElementById('app')?.hasAttribute('inert')).toBe(false);
  });
});
