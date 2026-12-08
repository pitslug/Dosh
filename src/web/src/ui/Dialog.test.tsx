import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render } from '@testing-library/react';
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
