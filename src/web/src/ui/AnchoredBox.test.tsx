import { act, createEvent, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AnchoredBox } from './AnchoredBox';

const HEIGHT = 100, WIDTH = 200;

/** Something on the page at a place the test chooses; the box itself measures 200 by 100. */
function anchorAt(rect: { top: number; left: number; width: number; height: number }) {
  const at = document.createElement('button');
  document.body.append(at);
  at.getBoundingClientRect = () => new DOMRect(rect.left, rect.top, rect.width, rect.height);
  return at;
}

function open(at: HTMLElement, props: Partial<Parameters<typeof AnchoredBox>[0]> = {}) {
  vi.spyOn(HTMLDivElement.prototype, 'getBoundingClientRect').mockImplementation(() => new DOMRect(0, 0, WIDTH, HEIGHT));
  const away = vi.fn(), escape = vi.fn();
  render(
    <AnchoredBox at={at} label="Box" focusFirst={() => screen.getByLabelText('Name').focus()} onAway={away} onEscape={escape} {...props}>
      <input aria-label="Name" />
      <button type="button">OK</button>
      <a href="#more">More</a>
      <button type="button" disabled>Off</button>
    </AnchoredBox>,
  );
  return { box: screen.getByRole('dialog', { name: 'Box' }), away, escape };
}

afterEach(() => { vi.restoreAllMocks(); document.body.replaceChildren(); });

describe('the box that opens at something on the page', () => {
  it('sits under it, in from its left edge, shown and focused', () => {
    const { box } = open(anchorAt({ top: 50, left: 30, width: 80, height: 20 }), { inset: 16 });
    expect([box.style.top, box.style.bottom, box.style.left, box.style.visibility]).toEqual(['76px', '', '46px', 'visible']);
    expect(document.activeElement).toBe(screen.getByLabelText('Name'));
  });

  it('lines up with its right edge when asked', () => {
    const { box } = open(anchorAt({ top: 50, left: 400, width: 80, height: 20 }), { align: 'right' });
    expect(box.style.left).toBe(`${480 - WIDTH}px`);
  });

  it('stays on screen at either side', () => {
    expect(open(anchorAt({ top: 50, left: window.innerWidth - 20, width: 20, height: 20 })).box.style.left).toBe(`${window.innerWidth - WIDTH - 8}px`);
    document.body.replaceChildren();
    expect(open(anchorAt({ top: 50, left: 10, width: 20, height: 20 }), { align: 'right', label: 'Box' }).box.style.left).toBe('8px');
  });

  it('hangs above it from the bottom edge where there is no room below, so it stays against it as it grows', () => {
    const top = window.innerHeight - 40;
    const { box } = open(anchorAt({ top, left: 30, width: 80, height: 20 }));
    expect([box.style.top, box.style.bottom]).toEqual(['', `${window.innerHeight - top + 6}px`]);
  });

  it('keeps Tab inside, past a button that is off', () => {
    const { box } = open(anchorAt({ top: 50, left: 30, width: 80, height: 20 }));
    const more = screen.getByText('More'), name = screen.getByLabelText('Name');
    act(() => more.focus());
    fireEvent.keyDown(more, { key: 'Tab' });
    expect(document.activeElement).toBe(name);
    fireEvent.keyDown(name, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(more);
    expect(box.contains(document.activeElement)).toBe(true);
  });

  it('tells its opener of Escape, and lets no key reach the page behind', () => {
    const page = vi.fn();
    const at = anchorAt({ top: 50, left: 30, width: 80, height: 20 });
    vi.spyOn(HTMLDivElement.prototype, 'getBoundingClientRect').mockImplementation(() => new DOMRect(0, 0, WIDTH, HEIGHT));
    const escape = vi.fn();
    render(<div onKeyDown={page}><AnchoredBox at={at} label="Box" focusFirst={() => {}} onAway={() => {}} onEscape={escape}><button type="button">OK</button></AnchoredBox></div>);
    fireEvent.keyDown(screen.getByText('OK'), { key: 'a' });
    expect(fireEvent.keyDown(screen.getByText('OK'), { key: 'Escape' })).toBe(false);
    expect(escape).toHaveBeenCalledTimes(1);
    expect(page).not.toHaveBeenCalled();
  });

  it('tells its opener of a press elsewhere, not of one inside or on the button that opened it', () => {
    const at = anchorAt({ top: 50, left: 30, width: 80, height: 20 });
    const { away } = open(at, { ownButton: () => at });
    fireEvent.mouseDown(screen.getByText('OK'));
    fireEvent.mouseDown(at);
    expect(away).not.toHaveBeenCalled();
    fireEvent.mouseDown(document.body);
    expect(away).toHaveBeenCalledTimes(1);
  });

  it('does nothing for a held Enter or Space on a button, and leaves a held Space in a text box to type', () => {
    open(anchorAt({ top: 50, left: 30, width: 80, height: 20 }));
    const ok = screen.getByText('OK'), name = screen.getByLabelText('Name');
    const held = (el: HTMLElement, key: string) => {
      const e = createEvent.keyDown(el, { key, repeat: true });
      fireEvent(el, e);
      return e.defaultPrevented;
    };
    expect([held(ok, 'Enter'), held(ok, ' '), held(name, 'Enter'), held(name, ' ')]).toEqual([true, true, true, false]);
  });
});
