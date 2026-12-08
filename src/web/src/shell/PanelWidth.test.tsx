import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { clampPanel, PANEL_DEFAULT, PANEL_KEY, PANEL_MAX, PANEL_MIN, panelStyle, readPanelWidth } from './panelWidth';
import { PanelGrip } from './PanelGrip';
import { usePanelWidth } from './usePanelWidth';

/**
 * The accounts side panel's width (owner, 8 December 2026): the person drags a handle on its right edge or uses the arrow
 * keys; it is clamped, stored per browser under one key (the same at every budget), validated on read, and reaches the
 * layout only as the custom property `--panel-w`.
 */
const reached: string[] = [];
function Harness() {
  const panel = usePanelWidth();
  return (
    <main data-testid="main" style={panelStyle(panel.width)} onKeyDown={(e) => reached.push(e.key)}>
      <aside><PanelGrip panel={panel} /></aside>
    </main>
  );
}
const grip = () => screen.getByRole('separator', { name: 'Resize the accounts panel' });
const main = () => screen.getByTestId('main');
const prop = () => main().style.getPropertyValue('--panel-w');
const stored = () => localStorage.getItem(PANEL_KEY);
// jsdom has no PointerEvent, so pointer events are sent as mouse events of the pointer types (React reads clientX).
const pointer = (type: string, clientX: number) => fireEvent(grip(), new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
const key = (k: string, extra: KeyboardEventInit = {}) => fireEvent.keyDown(grip(), { key: k, ...extra });

beforeEach(() => { localStorage.clear(); reached.length = 0; });
afterEach(cleanup);

describe('reading and clamping the stored panel width', () => {
  it('clamps to 200 and 420 px, in whole pixels', () => {
    expect([PANEL_MIN, PANEL_MAX, PANEL_DEFAULT]).toEqual([200, 420, 264]);
    expect(clampPanel(50)).toBe(200);
    expect(clampPanel(999)).toBe(420);
    expect(clampPanel(300.6)).toBe(301);
  });

  it('reads a finite number within the range, and ignores everything else', () => {
    expect(readPanelWidth('300')).toBe(300);
    expect(readPanelWidth('200')).toBe(200);
    expect(readPanelWidth('420')).toBe(420);
    for (const bad of [null, '', 'abc', '199', '421', '-5', '0', '"300"', '[300]', '{"w":300}', 'null', 'true', 'NaN', '1e999', '300px']) {
      expect(readPanelWidth(bad)).toBeNull();
    }
  });

  it('reaches the layout only as the --panel-w custom property, and not at all while the width is the default', () => {
    expect(panelStyle(null)).toBeUndefined();
    expect(panelStyle(320)).toEqual({ '--panel-w': '320px' });
  });
});

describe('the panel handle', () => {
  it('is a vertical separator with its value, range and a name, reachable by Tab', () => {
    render(<Harness />);
    expect(grip().getAttribute('aria-orientation')).toBe('vertical');
    expect(grip().getAttribute('aria-valuenow')).toBe('264');
    expect(grip().getAttribute('aria-valuemin')).toBe('200');
    expect(grip().getAttribute('aria-valuemax')).toBe('420');
    expect(grip().getAttribute('tabindex')).toBe('0');
    expect(prop()).toBe('');   // nothing set: the stylesheet's default width
  });

  it('follows a drag live and stores the width only on release', () => {
    render(<Harness />);
    pointer('pointerdown', 300);
    pointer('pointermove', 340);
    expect(prop()).toBe('304px');
    expect(grip().getAttribute('aria-valuenow')).toBe('304');
    expect(stored()).toBeNull();
    pointer('pointerup', 340);
    expect(stored()).toBe('304');
  });

  it('never goes below 200 or above 420 while dragging', () => {
    render(<Harness />);
    pointer('pointerdown', 300);
    pointer('pointermove', 900);
    expect(prop()).toBe('420px');
    pointer('pointermove', -900);
    expect(prop()).toBe('200px');
    pointer('pointerup', -900);
    expect(stored()).toBe('200');
  });

  it('ignores a move when no drag began, and a drag ends on a lost pointer', () => {
    render(<Harness />);
    pointer('pointermove', 500);
    expect(prop()).toBe('');
    pointer('pointerdown', 300);
    fireEvent.lostPointerCapture(grip());
    pointer('pointermove', 340);
    expect(prop()).toBe('');
  });

  it('is adjusted by the arrow keys, 8 px at a time and 32 with Shift, clamped, and stores each step', () => {
    render(<Harness />);
    expect(key('ArrowRight')).toBe(false);   // handled: the key is taken
    expect(prop()).toBe('272px');
    expect(stored()).toBe('272');
    key('ArrowRight', { shiftKey: true });
    expect(prop()).toBe('304px');
    key('ArrowLeft');
    expect(prop()).toBe('296px');
    key('ArrowLeft', { shiftKey: true });
    expect(prop()).toBe('');   // the default again: no custom property
    expect(stored()).toBeNull();   // back at the default: nothing differs, nothing is kept
    key('Home');
    expect(prop()).toBe('200px');
    key('ArrowLeft');
    expect(prop()).toBe('200px');
    key('End');
    expect(prop()).toBe('420px');
    key('ArrowRight', { shiftKey: true });
    expect(prop()).toBe('420px');
  });

  it('keeps the page\'s own shortcuts from seeing the keys the handle takes, while Tab passes', () => {
    render(<Harness />);
    for (const k of ['ArrowRight', 'ArrowLeft', 'Home', 'End']) key(k);
    expect(reached).toEqual([]);
    key('Tab');
    expect(reached).toEqual(['Tab']);
  });

  it('leaves other keys alone: Tab moves on and a letter does nothing', () => {
    render(<Harness />);
    expect(key('Tab')).toBe(true);
    expect(key('a')).toBe(true);
    expect(prop()).toBe('');
  });

  it('goes back to the default on a double-click, and forgets the stored width', () => {
    localStorage.setItem(PANEL_KEY, '350');
    render(<Harness />);
    expect(prop()).toBe('350px');
    fireEvent.doubleClick(grip());
    expect(prop()).toBe('');
    expect(stored()).toBeNull();
    expect(grip().getAttribute('aria-valuenow')).toBe('264');
  });

  it('starts from the stored width, the same wherever it is mounted, and ignores an invalid one', () => {
    localStorage.setItem(PANEL_KEY, '333');
    render(<Harness />);
    expect(prop()).toBe('333px');
    cleanup();
    for (const bad of ['10', '9999', 'wide', '{"a":1}']) {
      localStorage.setItem(PANEL_KEY, bad);
      render(<Harness />);
      expect(prop()).toBe('');
      expect(grip().getAttribute('aria-valuenow')).toBe('264');
      cleanup();
    }
  });

  it('keeps one stored width under one key, not one per budget', () => {
    expect(PANEL_KEY).toBe('accounts-panel-width');
    render(<Harness />);
    key('ArrowRight');
    expect(Object.keys(localStorage)).toEqual([PANEL_KEY]);
  });
});
