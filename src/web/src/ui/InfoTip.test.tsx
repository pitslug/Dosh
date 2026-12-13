import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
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
    render(<InfoTip label="About links"><a href="#x">A link</a></InfoTip>);
    const button = screen.getByRole('button', { name: 'About links' });
    fireEvent.click(button);
    const link = screen.getByText('A link');
    link.focus();
    expect(fireEvent.keyDown(link, { key: 'Escape' })).toBe(false);
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button);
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

  it('inside a dialog, a press on the tip does not close the dialog', () => {
    const onClose = vi.fn();
    render(<Dialog label="Test" onClose={onClose}><p>Text <InfoTip label="About the text"><span>Words</span></InfoTip></p></Dialog>);
    const button = screen.getByRole('button', { name: 'About the text' });
    fireEvent.click(button);
    fireEvent.mouseDown(screen.getByText('Words'));
    expect(onClose).not.toHaveBeenCalled();
    expect(button.getAttribute('aria-expanded')).toBe('true');
  });

  it('gives each tip its own id', () => {
    render(<div><InfoTip label="About one"><span>One</span></InfoTip><InfoTip label="About two"><span>Two</span></InfoTip></div>);
    const one = screen.getByRole('button', { name: 'About one' }).getAttribute('aria-controls');
    const two = screen.getByRole('button', { name: 'About two' }).getAttribute('aria-controls');
    expect(one).not.toBe(two);
  });
});
