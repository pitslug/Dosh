import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { ACCOUNTS_PANEL, DETAIL_PANEL, clampWidth, readWidth, widthStyle } from './panelWidth';
import { PanelGrip } from './PanelGrip';
import { usePanelWidth } from './usePanelWidth';

/**
 * The budget page's category detail panel (owner, 8 December 2026) is resized as the accounts panel is, from a handle on its
 * LEFT edge: 260 to 520 px, 320 by default, kept per browser under its own key (the same at every budget), validated on
 * read, reaching the layout only as `--detail-w`. The same hook and handle serve both, so the two must not affect each other.
 */
function Harness() {
  const accounts = usePanelWidth();
  const detail = usePanelWidth(DETAIL_PANEL);
  return (
    <main data-testid="main" style={{ ...widthStyle(ACCOUNTS_PANEL, accounts.width), ...widthStyle(DETAIL_PANEL, detail.width) }}>
      <aside id="accounts-panel"><PanelGrip panel={accounts} controls="accounts-panel" /></aside>
      <div className="inner"><aside className="detail" id="category-panel" /><PanelGrip panel={detail} side="left" label="Resize the category panel" controls="category-panel" panelOf={(g) => g.previousElementSibling as HTMLElement | null} /></div>
    </main>
  );
}
const detailGrip = () => screen.getByRole('separator', { name: 'Resize the category panel' });
const accountsGrip = () => screen.getByRole('separator', { name: 'Resize the accounts panel' });
const main = () => screen.getByTestId('main');
const detailProp = () => main().style.getPropertyValue('--detail-w');
const panelProp = () => main().style.getPropertyValue('--panel-w');
const stored = () => localStorage.getItem(DETAIL_PANEL.key);
// jsdom has no PointerEvent, so pointer events are sent as mouse events of the pointer types (React reads clientX).
const pointer = (el: HTMLElement, type: string, clientX: number) => fireEvent(el, new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
const key = (el: HTMLElement, k: string, extra: KeyboardEventInit = {}) => {
  const r = fireEvent.keyDown(el, { key: k, ...extra });
  fireEvent.keyUp(el, { key: k, ...extra });
  return r;
};

beforeEach(() => localStorage.clear());
afterEach(cleanup);

describe('the detail panel\'s range and storage', () => {
  it('is 260 to 520 px, 320 by default, under its own key and its own custom property', () => {
    expect([DETAIL_PANEL.min, DETAIL_PANEL.max, DETAIL_PANEL.usual]).toEqual([260, 520, 320]);
    expect(DETAIL_PANEL.key).toBe('detail-panel-width');
    expect(DETAIL_PANEL.key).not.toBe(ACCOUNTS_PANEL.key);
    expect(DETAIL_PANEL.prop).toBe('--detail-w');
    expect(clampWidth(DETAIL_PANEL, 100)).toBe(260);
    expect(clampWidth(DETAIL_PANEL, 900)).toBe(520);
    expect(clampWidth(DETAIL_PANEL, 333.4)).toBe(333);
  });

  it('reads a number within its own range and ignores the rest, the accounts range included', () => {
    expect(readWidth(DETAIL_PANEL, '400')).toBe(400);
    expect(readWidth(DETAIL_PANEL, '260')).toBe(260);
    expect(readWidth(DETAIL_PANEL, '520')).toBe(520);
    for (const bad of [null, '', 'wide', '259', '521', '220', '-1', '"400"', '[400]', '{"w":400}', 'null', '400px']) expect(readWidth(DETAIL_PANEL, bad)).toBeNull();
    // 230 is a fine accounts width and too narrow here; 480 is the reverse.
    expect(readWidth(ACCOUNTS_PANEL, '230')).toBe(230);
    expect(readWidth(DETAIL_PANEL, '230')).toBeNull();
    expect(readWidth(ACCOUNTS_PANEL, '480')).toBeNull();
    expect(readWidth(DETAIL_PANEL, '480')).toBe(480);
  });

  it('reaches the layout only as --detail-w, and not at all at the default', () => {
    expect(widthStyle(DETAIL_PANEL, null)).toBeUndefined();
    expect(widthStyle(DETAIL_PANEL, 400)).toEqual({ '--detail-w': '400px' });
  });
});

describe('the detail panel\'s handle', () => {
  it('is a vertical separator with its value and range', () => {
    render(<Harness />);
    expect(detailGrip().getAttribute('aria-orientation')).toBe('vertical');
    expect(detailGrip().getAttribute('aria-valuenow')).toBe('320');
    expect(detailGrip().getAttribute('aria-valuemin')).toBe('260');
    expect(detailGrip().getAttribute('aria-valuemax')).toBe('520');
    expect(detailGrip().getAttribute('tabindex')).toBe('0');
    expect(detailProp()).toBe('');
  });

  it('widens as it is dragged to the left (its edge is the left one), live, and stores only on release', () => {
    render(<Harness />);
    pointer(detailGrip(), 'pointerdown', 500);
    pointer(detailGrip(), 'pointermove', 440);
    expect(detailProp()).toBe('380px');
    expect(detailGrip().getAttribute('aria-valuenow')).toBe('380');
    expect(stored()).toBeNull();
    pointer(detailGrip(), 'pointermove', 530);
    expect(detailProp()).toBe('290px');
    pointer(detailGrip(), 'pointerup', 530);
    expect(stored()).toBe('290');
  });

  it('never goes below 260 or above 520 while dragging', () => {
    render(<Harness />);
    pointer(detailGrip(), 'pointerdown', 500);
    pointer(detailGrip(), 'pointermove', -900);
    expect(detailProp()).toBe('520px');
    pointer(detailGrip(), 'pointermove', 1900);
    expect(detailProp()).toBe('260px');
    pointer(detailGrip(), 'pointerup', 1900);
    expect(stored()).toBe('260');
  });

  it('moves with the arrow keys as its edge does: Left widens, Right narrows, 8 px or 32 with Shift, Home and End to the ends', () => {
    render(<Harness />);
    expect(key(detailGrip(), 'ArrowLeft')).toBe(false);
    expect(detailProp()).toBe('328px');
    expect(stored()).toBe('328');
    key(detailGrip(), 'ArrowLeft', { shiftKey: true });
    expect(detailProp()).toBe('360px');
    key(detailGrip(), 'ArrowRight');
    expect(detailProp()).toBe('352px');
    key(detailGrip(), 'ArrowRight', { shiftKey: true });
    expect(detailProp()).toBe('');   // 320: the default again, nothing stored
    expect(stored()).toBeNull();
    key(detailGrip(), 'Home');
    expect(detailProp()).toBe('260px');
    key(detailGrip(), 'ArrowRight');
    expect(detailProp()).toBe('260px');
    key(detailGrip(), 'End');
    expect(detailProp()).toBe('520px');
    key(detailGrip(), 'ArrowLeft', { shiftKey: true });
    expect(detailProp()).toBe('520px');
  });

  it('names the category panel it controls', () => {
    render(<Harness />);
    expect(detailGrip().getAttribute('aria-controls')).toBe('category-panel');
  });

  it('goes back to the default on a double-click and forgets the stored width', () => {
    localStorage.setItem(DETAIL_PANEL.key, '450');
    render(<Harness />);
    expect(detailProp()).toBe('450px');
    fireEvent.doubleClick(detailGrip());
    expect(detailProp()).toBe('');
    expect(stored()).toBeNull();
    expect(detailGrip().getAttribute('aria-valuenow')).toBe('320');
  });

  it('starts from the stored width, wherever it is mounted, and ignores an invalid one', () => {
    localStorage.setItem(DETAIL_PANEL.key, '410');
    render(<Harness />);
    expect(detailProp()).toBe('410px');
    cleanup();
    for (const bad of ['100', '9999', 'wide', '{"a":1}']) {
      localStorage.setItem(DETAIL_PANEL.key, bad);
      render(<Harness />);
      expect(detailProp()).toBe('');
      expect(detailGrip().getAttribute('aria-valuenow')).toBe('320');
      cleanup();
    }
  });
});

describe('where each handle starts from', () => {
  it('measures the panel it sizes on screen: the category panel for the left handle, the accounts aside for the other', () => {
    const rect = (width: number) => ({ width, height: 0, top: 0, left: 0, right: width, bottom: 0, x: 0, y: 0, toJSON: () => ({}) }) as DOMRect;
    const spy = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      return rect(this.classList.contains('detail') ? 400 : this.tagName === 'ASIDE' ? 300 : 0);
    });
    try {
      render(<Harness />);
      key(detailGrip(), 'ArrowLeft');
      expect(detailProp()).toBe('408px');      // 400 on screen, not the 320 in force
      key(accountsGrip(), 'ArrowRight');
      expect(panelProp()).toBe('308px');       // 300 on screen, not the 264 in force
      pointer(detailGrip(), 'pointerdown', 500);
      pointer(detailGrip(), 'pointermove', 480);
      expect(detailProp()).toBe('420px');   // the drag starts from 400 on screen
    } finally { spy.mockRestore(); }
  });
});

describe('the two handles', () => {
  it('do not affect each other: each has its own width, key, custom property and range', () => {
    render(<Harness />);
    key(accountsGrip(), 'ArrowRight');
    expect(panelProp()).toBe('272px');
    expect(detailProp()).toBe('');
    key(detailGrip(), 'ArrowLeft');
    expect(detailProp()).toBe('328px');
    expect(panelProp()).toBe('272px');
    expect(localStorage.getItem(ACCOUNTS_PANEL.key)).toBe('272');
    expect(localStorage.getItem(DETAIL_PANEL.key)).toBe('328');
    expect(Object.keys(localStorage).sort()).toEqual(['accounts-panel-width', 'detail-panel-width']);
    // A drag on one leaves the other alone, and resetting one leaves the other's stored width.
    pointer(detailGrip(), 'pointerdown', 500);
    pointer(detailGrip(), 'pointermove', 450);
    pointer(detailGrip(), 'pointerup', 450);
    expect(panelProp()).toBe('272px');
    fireEvent.doubleClick(accountsGrip());
    expect(panelProp()).toBe('');
    expect(detailProp()).toBe('378px');
    expect(localStorage.getItem(DETAIL_PANEL.key)).toBe('378');
    expect(localStorage.getItem(ACCOUNTS_PANEL.key)).toBeNull();
  });

  it('a stored width of one is never read as the other\'s', () => {
    localStorage.setItem(ACCOUNTS_PANEL.key, '300');
    render(<Harness />);
    expect(panelProp()).toBe('300px');
    expect(detailProp()).toBe('');
  });
});

describe('the detail panel in the stylesheets', () => {
  it('reads its width only as --detail-w (320 px by default), keeps the grid positioned for its handle, and draws the handle in the gap', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      const css = fs.readFileSync(file, 'utf8');
      // The width is the custom property (320 px by default), clamped to a share of the viewport (see PanelClamp.test.tsx).
      expect(css).toMatch(/^\.inner \{[^}]*grid-template-columns: minmax\(0, 1fr\) min\(var\(--detail-w, 320px\), max\(200px, calc\(\(100vw - 532px\) \* \.55\)\)\);[^}]*position: relative; \}/m);
      // The handle sits at the panel's left edge, by the same width.
      expect(css).toMatch(/\.panelgrip\.detailgrip \{ right: min\(var\(--detail-w, 320px\), max\(200px, calc\(\(100vw - 532px\) \* \.55\)\)\); \}/);
    }
  });
});
