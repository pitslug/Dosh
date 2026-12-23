import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { ACCOUNTS_PANEL, clampWidth, panelStyle, readWidth } from './panelWidth';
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
      <aside id="accounts-panel"><PanelGrip panel={panel} controls="accounts-panel" /></aside>
    </main>
  );
}
const grip = () => screen.getByRole('separator', { name: 'Resize the accounts panel' });
const main = () => screen.getByTestId('main');
const prop = () => main().style.getPropertyValue('--panel-w');
const stored = () => localStorage.getItem(ACCOUNTS_PANEL.key);
// jsdom has no PointerEvent, so pointer events are sent as mouse events of the pointer types (React reads clientX).
const pointer = (type: string, clientX: number) => fireEvent(grip(), new MouseEvent(type, { bubbles: true, cancelable: true, clientX, button: 0 }));
/** A key press: down, then up (a held key is `repeat` downs and one up, sent by the test). Returns whether the down was left alone. */
const key = (k: string, extra: KeyboardEventInit = {}) => {
  const r = fireEvent.keyDown(grip(), { key: k, ...extra });
  if (!extra.repeat) fireEvent.keyUp(grip(), { key: k, ...extra });
  return r;
};

beforeEach(() => { localStorage.clear(); reached.length = 0; });
afterEach(cleanup);

describe('reading and clamping the stored panel width', () => {
  it('clamps to 200 and 420 px, in whole pixels', () => {
    expect([ACCOUNTS_PANEL.min, ACCOUNTS_PANEL.max, ACCOUNTS_PANEL.usual]).toEqual([200, 420, 264]);
    expect(clampWidth(ACCOUNTS_PANEL, 50)).toBe(200);
    expect(clampWidth(ACCOUNTS_PANEL, 999)).toBe(420);
    expect(clampWidth(ACCOUNTS_PANEL, 300.6)).toBe(301);
  });

  it('reads a finite number within the range, and ignores everything else', () => {
    expect(readWidth(ACCOUNTS_PANEL, '300')).toBe(300);
    expect(readWidth(ACCOUNTS_PANEL, '200')).toBe(200);
    expect(readWidth(ACCOUNTS_PANEL, '420')).toBe(420);
    for (const bad of [null, '', 'abc', '199', '421', '-5', '0', '"300"', '[300]', '{"w":300}', 'null', 'true', 'NaN', '1e999', '300px']) {
      expect(readWidth(ACCOUNTS_PANEL, bad)).toBeNull();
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
    localStorage.setItem(ACCOUNTS_PANEL.key, '350');
    render(<Harness />);
    expect(prop()).toBe('350px');
    fireEvent.doubleClick(grip());
    expect(prop()).toBe('');
    expect(stored()).toBeNull();
    expect(grip().getAttribute('aria-valuenow')).toBe('264');
  });

  it('starts from the stored width, the same wherever it is mounted, and ignores an invalid one', () => {
    localStorage.setItem(ACCOUNTS_PANEL.key, '333');
    render(<Harness />);
    expect(prop()).toBe('333px');
    cleanup();
    for (const bad of ['10', '9999', 'wide', '{"a":1}']) {
      localStorage.setItem(ACCOUNTS_PANEL.key, bad);
      render(<Harness />);
      expect(prop()).toBe('');
      expect(grip().getAttribute('aria-valuenow')).toBe('264');
      cleanup();
    }
  });

  it('keeps one stored width under one key, not one per budget', () => {
    expect(ACCOUNTS_PANEL.key).toBe('accounts-panel-width');
    render(<Harness />);
    key('ArrowRight');
    expect(Object.keys(localStorage)).toEqual([ACCOUNTS_PANEL.key]);
  });
});

describe('the panel handle: held keys, modifiers, mouse buttons and its name', () => {
  it('writes the width once, on key up, however long an arrow is held; the page follows it live', () => {
    const write = vi.spyOn(Storage.prototype, 'setItem');
    try {
      render(<Harness />);
      for (let i = 0; i < 6; i++) expect(fireEvent.keyDown(grip(), { key: 'ArrowRight', repeat: i > 0 })).toBe(false);
      expect(prop()).toBe('312px');   // six steps of 8
      expect(write).not.toHaveBeenCalled();
      expect(stored()).toBeNull();
      fireEvent.keyUp(grip(), { key: 'ArrowRight' });
      expect(write).toHaveBeenCalledTimes(1);
      expect(stored()).toBe('312');
    } finally { write.mockRestore(); }
  });

  it('writes a width a key left when the focus leaves before the key comes up, and nothing when no key changed it', () => {
    render(<Harness />);
    fireEvent.keyDown(grip(), { key: 'ArrowRight' });
    expect(stored()).toBeNull();
    fireEvent.blur(grip());
    expect(stored()).toBe('272');
    localStorage.clear();
    fireEvent.blur(grip());
    fireEvent.keyUp(grip(), { key: 'ArrowRight' });
    expect(stored()).toBeNull();
  });

  it('lets Ctrl, Meta and Alt combinations through, so undo and redo still work with the focus on it, and they change no width', () => {
    render(<Harness />);
    for (const extra of [{ ctrlKey: true }, { metaKey: true }, { altKey: true }]) {
      expect(fireEvent.keyDown(grip(), { key: 'z', ...extra })).toBe(true);
      expect(fireEvent.keyDown(grip(), { key: 'ArrowRight', ...extra })).toBe(true);
      expect(fireEvent.keyDown(grip(), { key: 'Home', ...extra })).toBe(true);
    }
    expect(reached.filter((k) => k === 'z')).toHaveLength(3);   // the page's own handler saw Ctrl+Z, Meta+Z and Alt+Z
    expect(prop()).toBe('');
    expect(stored()).toBeNull();
  });

  it('names the panel it controls', () => {
    render(<Harness />);
    expect(grip().getAttribute('aria-controls')).toBe('accounts-panel');
    expect(document.getElementById('accounts-panel')).not.toBeNull();
  });

  it('does nothing on a press of a non-primary mouse button', () => {
    render(<Harness />);
    for (const button of [1, 2]) {
      fireEvent(grip(), new MouseEvent('pointerdown', { bubbles: true, cancelable: true, clientX: 300, button }));
      pointer('pointermove', 340);
      fireEvent(grip(), new MouseEvent('pointerup', { bubbles: true, cancelable: true, clientX: 340, button }));
    }
    expect(prop()).toBe('');
    expect(stored()).toBeNull();
  });
});
