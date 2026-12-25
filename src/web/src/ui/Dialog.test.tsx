import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { Dialog } from './Dialog';

/**
 * Where a dialog gives the focus back to the control that opened it, it may do so quietly (`focusVisible: false`, where the
 * browser knows the option): the account dialog does, so a keyboard close does not leave the row's pencil standing in for its dot.
 */
afterEach(cleanup);

function closeWith(props: { returnFocusQuietly?: boolean }) {
  const opener = document.createElement('button');
  document.body.appendChild(opener);
  opener.focus();
  const calls: unknown[][] = [];
  const spy = vi.spyOn(HTMLElement.prototype, 'focus').mockImplementation(function (this: HTMLElement, ...args: unknown[]) { if (this === opener) calls.push(args); });
  try {
    const view = render(<Dialog label="Test" onClose={() => {}} {...props}><input /></Dialog>);
    view.unmount();
  } finally { spy.mockRestore(); opener.remove(); }
  return calls;
}

describe('the dialog\'s return of the focus', () => {
  it('is an ordinary focus by default', () => {
    expect(closeWith({})).toEqual([[]]);
  });

  it('is a quiet one, focusVisible false, when asked', () => {
    expect(closeWith({ returnFocusQuietly: true })).toEqual([[{ focusVisible: false }]]);
  });
});

describe('Tab in the dialog', () => {
  const tab = (shiftKey: boolean) => fireEvent.keyDown(document.activeElement as Element, { key: 'Tab', shiftKey });

  it('wraps from a heading that holds the focus, which Tab itself never reaches', () => {
    render(<Dialog label="Test" onClose={() => {}}><h2 tabIndex={-1}>Top</h2><button>First</button><button>Middle</button><button>Last</button></Dialog>);
    const heading = screen.getByRole('heading');
    heading.focus();
    expect(tab(true)).toBe(false);
    expect(document.activeElement).toBe(screen.getByText('Last'));
    // Forwards there is somewhere to go, so the browser moves it.
    heading.focus();
    expect(tab(false)).toBe(true);
  });

  it('leaves the browser to move from text part way down, and wraps at both ends', () => {
    render(<Dialog label="Test" onClose={() => {}}><button>First</button><p tabIndex={-1}>Between</p><button>Last</button><p tabIndex={-1}>End</p></Dialog>);
    screen.getByText('Between').focus();
    expect([tab(true), tab(false)]).toEqual([true, true]);
    screen.getByText('End').focus();
    expect(tab(true)).toBe(true);
    expect(tab(false)).toBe(false);
    expect(document.activeElement).toBe(screen.getByText('First'));
    expect(tab(true)).toBe(false);
    expect(document.activeElement).toBe(screen.getByText('Last'));
  });
});
