import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useRef } from 'react';
import { ACCOUNTS_PANEL, DETAIL_PANEL, accountsCapBudget, accountsCapPlain, detailCap, panelStyle, widthStyle, type WidthSpec } from './panelWidth';
import { PanelGrip } from './PanelGrip';
import { usePanelWidth } from './usePanelWidth';

/**
 * One authority for a panel's width (review, 8 December 2026): `usePanelWidth` works out the width SHOWN, the stored width
 * limited by what the window leaves (the cap), and sets the custom property to it; the stylesheet only reads the property.
 * The handle works on the width shown. A width stored on a wide screen is kept as it is, so a wide window gets it back.
 */
const original = window.innerWidth;
function setViewport(w: number) {
  Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: w });
  act(() => { window.dispatchEvent(new Event('resize')); });
}
function Accounts({ cap = accountsCapBudget }: { cap?: (vw: number) => number }) {
  const panel = usePanelWidth(ACCOUNTS_PANEL, cap);
  return <main data-testid="main" style={panelStyle(panel.width)}><aside id="accounts-panel"><PanelGrip panel={panel} controls="accounts-panel" /></aside></main>;
}
function Detail() {
  const panel = usePanelWidth(DETAIL_PANEL, detailCap);
  return <main data-testid="main" style={widthStyle(DETAIL_PANEL, panel.width)}><div className="inner"><aside id="category-panel" className="detail" />
    <PanelGrip panel={panel} side="left" label="Resize the category panel" controls="category-panel" panelOf={(g) => g.previousElementSibling as HTMLElement | null} /></div></main>;
}
const grip = (name = 'Resize the accounts panel') => screen.getByRole('separator', { name });
const prop = (name: string) => screen.getByTestId('main').style.getPropertyValue(name);
const pointer = (el: HTMLElement, type: string, clientX: number) => fireEvent(el, new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
const press = (el: HTMLElement, k: string, extra: KeyboardEventInit = {}) => { fireEvent.keyDown(el, { key: k, ...extra }); fireEvent.keyUp(el, { key: k, ...extra }); };
const stored = (spec: WidthSpec) => localStorage.getItem(spec.key);

beforeEach(() => localStorage.clear());
afterEach(() => { cleanup(); Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: original }); });

/** A harness that records what each render drew and how many there were. */
function Counted({ log, cap = accountsCapBudget }: { log: { styles: string[]; renders: number }; cap?: (vw: number) => number }) {
  const panel = usePanelWidth(ACCOUNTS_PANEL, cap);
  const renders = useRef(0);
  renders.current += 1;
  log.renders = renders.current;
  log.styles.push(String(panelStyle(panel.width)?.['--panel-w' as keyof React.CSSProperties] ?? ''));
  return <main data-testid="main" style={panelStyle(panel.width)}><aside id="accounts-panel"><PanelGrip panel={panel} controls="accounts-panel" /></aside></main>;
}

describe('the first render and the renders after', () => {
  it('already carries the capped width on the first render, not one drawn at the stored width and corrected after', () => {
    setViewport(1000);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    const log = { styles: [] as string[], renders: 0 };
    render(<Counted log={log} />);
    expect(log.styles[0]).toBe('210px');
    expect(log.styles.every((x) => x === '210px')).toBe(true);
  });

  it('re-renders only when a resize changes what is shown, not on every resize', () => {
    setViewport(1700);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    const log = { styles: [] as string[], renders: 0 };
    render(<Counted log={log} />);
    const before = log.renders;
    setViewport(1750);                      // the cap moves (525 to 548) but stays above the range's widest: nothing shown changes
    setViewport(1800);
    expect(log.renders).toBe(before);
    setViewport(1000);                      // now the cap bites: 210
    expect(log.renders).toBe(before + 1);
    expect(log.styles.at(-1)).toBe('210px');
    setViewport(1010);                      // 214: shown again
    expect(log.renders).toBe(before + 2);
    setViewport(1010);                      // the same width again: nothing
    expect(log.renders).toBe(before + 2);
  });
});

describe('what the window leaves a panel (the cap, per page)', () => {
  it('keeps room for the budget table (460 px) and the category panel on the budget page, 45% and 55% of the rest', () => {
    expect(accountsCapBudget(960)).toBe(192);   // (960 - 532) * .45
    expect(detailCap(960)).toBe(235);           // (960 - 532) * .55
    expect(accountsCapBudget(1700)).toBe(525);
    expect(detailCap(1700)).toBe(642);
    // Never under the least a panel is drawn at.
    expect(accountsCapBudget(700)).toBe(170);
    expect(detailCap(700)).toBe(200);
  });

  it('keeps only a plain 600 px of content on every other page: nothing is held back for a category panel that is not there', () => {
    expect(accountsCapPlain(960)).toBe(304);    // 960 - 40 - 16 - 600
    expect(accountsCapPlain(960)).toBeGreaterThan(accountsCapBudget(960));
    expect(accountsCapPlain(1400)).toBe(744);
    expect(accountsCapPlain(700)).toBe(170);
  });
});

describe('a handle on a clamped width', () => {
  it('shows the stored width limited by the cap: the property, aria-valuenow and aria-valuemax are what is shown', () => {
    setViewport(1000);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    render(<Accounts />);
    expect(prop('--panel-w')).toBe('210px');
    expect(grip().getAttribute('aria-valuenow')).toBe('210');
    expect(grip().getAttribute('aria-valuemax')).toBe('210');   // min(420, cap)
    expect(grip().getAttribute('aria-valuemin')).toBe('200');
    expect(grip().hasAttribute('aria-disabled')).toBe(false);
    expect(stored(ACCOUNTS_PANEL)).toBe('420');   // kept untouched
  });

  it('with no stored width shows the default limited by the cap, and the default itself where there is room', () => {
    setViewport(1000);
    render(<Accounts />);
    expect(prop('--panel-w')).toBe('210px');
    cleanup();
    setViewport(1400);
    render(<Accounts />);
    expect(prop('--panel-w')).toBe('');
    expect(grip().getAttribute('aria-valuenow')).toBe('264');
  });

  it('writes nothing when it is made wider at the cap, by key or by drag, and keeps the stored width', () => {
    setViewport(1000);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    const write = vi.spyOn(Storage.prototype, 'setItem');
    try {
      render(<Accounts />);
      press(grip(), 'ArrowRight');
      press(grip(), 'ArrowRight', { shiftKey: true });
      press(grip(), 'End');
      pointer(grip(), 'pointerdown', 300);
      pointer(grip(), 'pointermove', 400);
      pointer(grip(), 'pointerup', 400);
      expect(prop('--panel-w')).toBe('210px');
      expect(write).not.toHaveBeenCalled();
      expect(stored(ACCOUNTS_PANEL)).toBe('420');
    } finally { write.mockRestore(); }
  });

  it('writes the new, smaller width when it is made narrower from the cap, by key or by drag', () => {
    setViewport(1000);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    render(<Accounts />);
    press(grip(), 'ArrowLeft');
    expect(prop('--panel-w')).toBe('202px');   // from 210 shown, not from 420 stored
    expect(grip().getAttribute('aria-valuenow')).toBe('202');
    expect(stored(ACCOUNTS_PANEL)).toBe('202');
    cleanup();
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    render(<Accounts />);
    pointer(grip(), 'pointerdown', 300);
    pointer(grip(), 'pointermove', 295);
    expect(stored(ACCOUNTS_PANEL)).toBe('420');   // a drag stores on release
    pointer(grip(), 'pointerup', 295);
    expect(prop('--panel-w')).toBe('205px');
    expect(stored(ACCOUNTS_PANEL)).toBe('205');
  });

  it('is disabled where the cap is under the range\'s least: it shows the cap, ignores keys and drags and writes nothing', () => {
    setViewport(800);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    const write = vi.spyOn(Storage.prototype, 'setItem');
    try {
      render(<Accounts />);
      expect(grip().getAttribute('aria-disabled')).toBe('true');
      expect(prop('--panel-w')).toBe('170px');
      expect(grip().getAttribute('aria-valuenow')).toBe('170');
      // A valid range: with nothing to move, the least and the most are the width shown too.
      expect(grip().getAttribute('aria-valuemin')).toBe('170');
      expect(grip().getAttribute('aria-valuemax')).toBe('170');
      for (const k of ['ArrowLeft', 'ArrowRight', 'Home', 'End']) press(grip(), k);
      pointer(grip(), 'pointerdown', 300);
      pointer(grip(), 'pointermove', 250);
      pointer(grip(), 'pointerup', 250);
      fireEvent.doubleClick(grip());
      expect(prop('--panel-w')).toBe('170px');
      expect(write).not.toHaveBeenCalled();
      expect(stored(ACCOUNTS_PANEL)).toBe('420');
    } finally { write.mockRestore(); }
  });

  it('gets a wider window\'s stored width back, and gives the cap back when the window narrows again', () => {
    setViewport(1000);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    render(<Accounts />);
    expect(prop('--panel-w')).toBe('210px');
    setViewport(1700);
    expect(prop('--panel-w')).toBe('420px');
    expect(grip().getAttribute('aria-valuenow')).toBe('420');
    expect(grip().getAttribute('aria-valuemax')).toBe('420');
    setViewport(800);
    expect(prop('--panel-w')).toBe('170px');
    expect(grip().getAttribute('aria-disabled')).toBe('true');
    setViewport(1700);
    expect(grip().hasAttribute('aria-disabled')).toBe(false);
    expect(prop('--panel-w')).toBe('420px');
    expect(stored(ACCOUNTS_PANEL)).toBe('420');
  });

  it('a double-click forgets the stored width and shows the default, limited by the cap', () => {
    setViewport(1000);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    render(<Accounts />);
    fireEvent.doubleClick(grip());
    expect(stored(ACCOUNTS_PANEL)).toBeNull();
    expect(prop('--panel-w')).toBe('210px');
  });

  it('on a register is capped by the plain content minimum, so it can be wider than on the budget page at the same window', () => {
    setViewport(960);
    localStorage.setItem(ACCOUNTS_PANEL.key, '420');
    render(<Accounts cap={accountsCapPlain} />);
    expect(prop('--panel-w')).toBe('304px');
    expect(grip().getAttribute('aria-valuemax')).toBe('304');
    cleanup();
    render(<Accounts cap={accountsCapBudget} />);
    expect(prop('--panel-w')).toBe('192px');
    expect(grip().getAttribute('aria-disabled')).toBe('true');   // 192 is under the least, 200
  });

  it('the category panel\'s handle works the same way: shown, limited, disabled under its least (260), kept wide', () => {
    setViewport(1100);
    localStorage.setItem(DETAIL_PANEL.key, '520');
    render(<Detail />);
    const g = () => grip('Resize the category panel');
    expect(prop('--detail-w')).toBe('312px');
    expect(g().getAttribute('aria-valuenow')).toBe('312');
    expect(g().getAttribute('aria-valuemax')).toBe('312');
    press(g(), 'ArrowLeft');                      // its edge moves left: wider, at the cap: nothing
    expect(stored(DETAIL_PANEL)).toBe('520');
    press(g(), 'ArrowRight');                     // narrower: written from the width shown
    expect(prop('--detail-w')).toBe('304px');
    expect(stored(DETAIL_PANEL)).toBe('304');
    cleanup();
    setViewport(1000);                            // cap 257, under 260
    localStorage.setItem(DETAIL_PANEL.key, '520');
    render(<Detail />);
    expect(g().getAttribute('aria-disabled')).toBe('true');
    expect(prop('--detail-w')).toBe('257px');
    press(g(), 'ArrowRight');
    expect(stored(DETAIL_PANEL)).toBe('520');
  });
});
