import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { InfoTip } from './InfoTip';
import { Dialog } from './Dialog';

/**
 * The click-to-open "i" (owner, 13 December 2026): a real button that opens a short explanation beside it. A click opens
 * and closes it, never a hover; Escape, or a press outside, closes it; a held key does nothing; inside a window or a
 * dialog, Escape closes only the tip.
 */
afterEach(cleanup);

function tipOf(button: HTMLElement) {
  const id = button.getAttribute('aria-controls');
  expect(id).toBeTruthy();
  const tip = document.getElementById(id as string);
  expect(tip).not.toBeNull();
  return tip as HTMLElement;
}

function renderTip() {
  render(<div><p>Outside</p><InfoTip label="About LVR"><span>LVR is the debt over the value.</span><span>Offset is not taken off.</span></InfoTip></div>);
  return screen.getByRole('button', { name: 'About LVR' });
}

describe('the i icon', () => {
  it('is a plain button named by its caller, closed to begin with', () => {
    const button = renderTip();
    expect(button.getAttribute('type')).toBe('button');
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(tipOf(button).hidden).toBe(true);
  });

  it('opens on a click, says so, and its words are reached through aria-controls', () => {
    const button = renderTip();
    fireEvent.click(button);
    expect(button.getAttribute('aria-expanded')).toBe('true');
    const tip = tipOf(button);
    expect(tip.hidden).toBe(false);
    expect(tip.textContent).toContain('LVR is the debt over the value.');
    expect(tip.textContent).toContain('Offset is not taken off.');
  });

  it('does not open on a hover alone', () => {
    const button = renderTip();
    fireEvent.mouseEnter(button);
    fireEvent.mouseOver(button);
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });

  it('closes on a second click', () => {
    const button = renderTip();
    fireEvent.click(button);
    fireEvent.click(button);
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(tipOf(button).hidden).toBe(true);
  });

  it('closes on Escape, which it keeps from anything around it, and the focus stays on the button', () => {
    const button = renderTip();
    button.focus();
    fireEvent.click(button);
    expect(fireEvent.keyDown(button, { key: 'Escape' })).toBe(false);
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button);
  });

  it('leaves Escape alone while it is closed', () => {
    const button = renderTip();
    expect(fireEvent.keyDown(button, { key: 'Escape' })).toBe(true);
  });

  it('closes on Escape pressed inside the tip, and puts the focus back on the button', () => {
    // A tip carries no links; a person can still put the focus on its words (here a span that takes it, as a reader may).
    render(<InfoTip label="About words"><span tabIndex={-1}>Words</span></InfoTip>);
    const button = screen.getByRole('button', { name: 'About words' });
    fireEvent.click(button);
    const words = screen.getByText('Words');
    words.focus();
    expect(fireEvent.keyDown(words, { key: 'Escape' })).toBe(false);
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button);
  });

  it('closing on a resize while the focus is in the tip puts the focus on the button', async () => {
    render(<InfoTip label="About words"><span tabIndex={-1}>Words</span></InfoTip>);
    const button = screen.getByRole('button', { name: 'About words' });
    fireEvent.click(button);
    const words = screen.getByText('Words');
    words.focus();
    // The scroll and resize listeners start a frame after opening (`useCloseOnScroll`).
    await waitFor(() => {
      fireEvent(window, new Event('resize'));
      expect(button.getAttribute('aria-expanded')).toBe('false');
    });
    expect(document.activeElement).toBe(button);
  });

  it('closing on a press outside while the focus is in the tip puts the focus on the button', () => {
    render(<div><p>Outside</p><InfoTip label="About words"><span tabIndex={-1}>Words</span></InfoTip></div>);
    const button = screen.getByRole('button', { name: 'About words' });
    fireEvent.click(button);
    screen.getByText('Words').focus();
    fireEvent.mouseDown(screen.getByText('Outside'));
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button);
  });

  it('closes when the focus leaves for something outside, but not for nowhere or for the tip', () => {
    render(<div><input aria-label="Elsewhere" /><InfoTip label="About words"><span tabIndex={-1}>Words</span></InfoTip></div>);
    const button = screen.getByRole('button', { name: 'About words' });
    fireEvent.click(button);
    fireEvent.blur(button, { relatedTarget: null });
    expect(button.getAttribute('aria-expanded')).toBe('true');
    fireEvent.blur(button, { relatedTarget: screen.getByText('Words') });
    expect(button.getAttribute('aria-expanded')).toBe('true');
    fireEvent.blur(screen.getByText('Words'), { relatedTarget: button });
    expect(button.getAttribute('aria-expanded')).toBe('true');
    fireEvent.blur(button, { relatedTarget: screen.getByRole('textbox', { name: 'Elsewhere' }) });
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });

  it('closes when the focus leaves the tip for something outside', () => {
    render(<div><input aria-label="Elsewhere" /><InfoTip label="About words"><span tabIndex={-1}>Words</span></InfoTip></div>);
    const button = screen.getByRole('button', { name: 'About words' });
    fireEvent.click(button);
    fireEvent.blur(screen.getByText('Words'), { relatedTarget: screen.getByRole('textbox', { name: 'Elsewhere' }) });
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });

  it('keeps a click on the i or on its words from reaching a row or figure around it', () => {
    const onRow = vi.fn();
    render(<div onClick={onRow}><InfoTip label="About the row"><span>Words</span></InfoTip></div>);
    const button = screen.getByRole('button', { name: 'About the row' });
    fireEvent.click(button);
    fireEvent.click(screen.getByText('Words'));
    expect(onRow).not.toHaveBeenCalled();
    expect(button.getAttribute('aria-expanded')).toBe('true');
  });

  it('keeps a tip taller than the room above and below inside the window', () => {
    render(<InfoTip label="About a lot"><span>Many words</span></InfoTip>);
    const button = screen.getByRole('button', { name: 'About a lot' });
    const tip = tipOf(button);
    const rect = (top: number, height: number) => ({ top, bottom: top + height, left: 10, right: 30, width: 20, height, x: 10, y: top, toJSON: () => ({}) }) as DOMRect;
    vi.spyOn(button, 'getBoundingClientRect').mockReturnValue(rect(innerHeight / 2, 20));
    Object.defineProperty(tip, 'offsetHeight', { configurable: true, value: innerHeight - 16 });
    Object.defineProperty(tip, 'offsetWidth', { configurable: true, value: 200 });
    fireEvent.click(button);
    const top = parseFloat(tip.style.top);
    expect(top).toBeGreaterThanOrEqual(8);
    expect(top + innerHeight - 16).toBeLessThanOrEqual(innerHeight - 8);
  });

  it('is drawn where it was placed even when an ancestor is its containing block (a size container, a transform)', () => {
    render(<InfoTip label="About an offset"><span>Words</span></InfoTip>);
    const button = screen.getByRole('button', { name: 'About an offset' });
    const tip = tipOf(button);
    const rect = (left: number, top: number, width: number, height: number) =>
      ({ top, bottom: top + height, left, right: left + width, width, height, x: left, y: top, toJSON: () => ({}) }) as DOMRect;
    vi.spyOn(button, 'getBoundingClientRect').mockReturnValue(rect(100, 200, 20, 20));
    Object.defineProperty(tip, 'offsetHeight', { configurable: true, value: 50 });
    Object.defineProperty(tip, 'offsetWidth', { configurable: true, value: 200 });
    // The containing block starts 40 px right of and 30 px below the window's corner, so the tip is drawn that far off
    // whatever its style says.
    vi.spyOn(tip, 'getBoundingClientRect').mockImplementation(() => rect(parseFloat(tip.style.left) + 40, parseFloat(tip.style.top) + 30, 200, 50));
    fireEvent.click(button);
    const drawn = tip.getBoundingClientRect();
    expect(drawn.left).toBe(100);
    expect(drawn.top).toBe(222);
  });

  it('closes on a press outside, but not on one inside the tip', () => {
    const button = renderTip();
    fireEvent.click(button);
    fireEvent.mouseDown(tipOf(button));
    expect(button.getAttribute('aria-expanded')).toBe('true');
    fireEvent.mouseDown(screen.getByText('Outside'));
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });

  it('takes no action on a held Enter or Space', () => {
    const button = renderTip();
    fireEvent.click(button);
    expect(fireEvent.keyDown(button, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(button, { key: ' ', repeat: true })).toBe(false);
    expect(button.getAttribute('aria-expanded')).toBe('true');
  });

  it('keeps a click on its words from reaching a label around it', () => {
    render(<label><input type="checkbox" /> Box <InfoTip label="About the box"><span>Words</span></InfoTip></label>);
    const box = screen.getByRole('checkbox') as HTMLInputElement;
    fireEvent.click(screen.getByRole('button', { name: 'About the box' }));
    fireEvent.click(screen.getByText('Words'));
    expect(box.checked).toBe(false);
  });

  it('inside a dialog, Escape closes only the tip; the next Escape closes the dialog', () => {
    const onClose = vi.fn();
    render(<Dialog label="Test" onClose={onClose}><h2>Heading <InfoTip label="About the heading"><span>Words</span></InfoTip></h2></Dialog>);
    const button = screen.getByRole('button', { name: 'About the heading' });
    fireEvent.click(button);
    fireEvent.keyDown(button, { key: 'Escape' });
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(onClose).not.toHaveBeenCalled();
    fireEvent.keyDown(button, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('in a dialog heading above a box, does not take the dialog\'s opening focus', () => {
    render(<Dialog label="Test" onClose={() => {}}><h2>Heading <InfoTip label="About the heading"><span>Words</span></InfoTip></h2><input aria-label="Name" /></Dialog>);
    expect(document.activeElement).toBe(screen.getByRole('textbox', { name: 'Name' }));
  });

  it('gives each tip its own id', () => {
    render(<div><InfoTip label="About one"><span>One</span></InfoTip><InfoTip label="About two"><span>Two</span></InfoTip></div>);
    const one = screen.getByRole('button', { name: 'About one' }).getAttribute('aria-controls');
    const two = screen.getByRole('button', { name: 'About two' }).getAttribute('aria-controls');
    expect(one).not.toBe(two);
  });
});
