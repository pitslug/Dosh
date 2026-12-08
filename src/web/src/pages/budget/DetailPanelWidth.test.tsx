import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import { budgetViewKey } from '../../budgets/paths';

// The budget page's category panel: its width is the person's (owner, 8 December 2026), `--detail-w` on the page's `.inner`.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

const innerWidth = window.innerWidth;
// A wide window, so the viewport cap (usePanelWidth) leaves the stored widths as they are.
beforeEach(() => { sessionStorage.clear(); localStorage.clear(); Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: 1800 }); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: innerWidth }); });

function open(layout: 'list' | 'runway' | 'board') {
  localStorage.setItem(budgetViewKey(FIXTURE_BUDGET_ID), JSON.stringify({ scale: 'month', mode: 'now', layout }));
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget?month=2026-12`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const inner = () => document.querySelector('.inner') as HTMLElement;
const grip = () => screen.getByRole('separator', { name: 'Resize the category panel' });

describe.each(['list', 'runway', 'board'] as const)('the category panel\'s width on the %s layout', (layout) => {
  it('has a handle on its left edge while a category panel is shown, and none of the layout\'s own', async () => {
    open(layout);
    expect(await screen.findByRole('complementary', { name: /^About / })).toBeTruthy();
    expect(grip().parentElement).toBe(inner());
    // Beside the panel, in the page's own grid, ahead of nothing else: the panel is the handle's previous sibling.
    expect((grip().previousElementSibling as HTMLElement).classList.contains('detail')).toBe(true);
    // It names the panel it sizes, by an id the panel really has.
    expect(document.getElementById(grip().getAttribute('aria-controls') ?? '')).toBe(grip().previousElementSibling);
  });

  it('takes the stored width into the page as --detail-w, and ignores an invalid stored one', async () => {
    localStorage.setItem('detail-panel-width', '400');
    open(layout);
    await screen.findByRole('complementary', { name: /^About / });
    expect(inner().style.getPropertyValue('--detail-w')).toBe('400px');
    expect(grip().getAttribute('aria-valuenow')).toBe('400');
    cleanup();
    localStorage.setItem('detail-panel-width', '9');
    open(layout);
    await screen.findByRole('complementary', { name: /^About / });
    expect(inner().style.getPropertyValue('--detail-w')).toBe('');
  });

  it('shows the stored width limited by what the window leaves, and keeps what was stored', async () => {
    Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: 1100 });
    localStorage.setItem('detail-panel-width', '520');
    open(layout);
    await screen.findByRole('complementary', { name: /^About / });
    expect(inner().style.getPropertyValue('--detail-w')).toBe('312px');   // (1100 - 532) * .55
    expect(grip().getAttribute('aria-valuenow')).toBe('312');
    expect(grip().getAttribute('aria-valuemax')).toBe('312');
    expect(localStorage.getItem('detail-panel-width')).toBe('520');
  });

  it('starts a change from the category panel\'s width on screen', async () => {
    const spy = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      const w = this.classList.contains('detail') ? 400 : 0;
      return { width: w, height: 0, top: 0, left: 0, right: w, bottom: 0, x: 0, y: 0, toJSON: () => ({}) } as DOMRect;
    });
    try {
      open(layout);
      await screen.findByRole('complementary', { name: /^About / });
      fireEvent.keyDown(grip(), { key: 'ArrowLeft' });
      fireEvent.keyUp(grip(), { key: 'ArrowLeft' });
      expect(inner().style.getPropertyValue('--detail-w')).toBe('408px');
    } finally { spy.mockRestore(); }
  });

  it('is set by the handle, stored under its own key only, and put back by a double-click', async () => {
    open(layout);
    await screen.findByRole('complementary', { name: /^About / });
    fireEvent.keyDown(grip(), { key: 'ArrowLeft', shiftKey: true });
    fireEvent.keyUp(grip(), { key: 'ArrowLeft', shiftKey: true });
    expect(inner().style.getPropertyValue('--detail-w')).toBe('352px');
    expect(localStorage.getItem('detail-panel-width')).toBe('352');
    expect(localStorage.getItem('accounts-panel-width')).toBeNull();
    expect(document.querySelector('main.shell')?.getAttribute('style') ?? '').not.toContain('--detail-w');
    fireEvent.doubleClick(grip());
    expect(inner().style.getPropertyValue('--detail-w')).toBe('');
    expect(localStorage.getItem('detail-panel-width')).toBeNull();
  });
});
