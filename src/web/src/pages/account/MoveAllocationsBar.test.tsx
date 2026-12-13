import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MoveAllocationsBar } from './SelectionBar';
import { MOVE_ALLOCATIONS_TEXT } from '../../labels';

afterEach(cleanup);

// "Move the allocations too?" (owner, 5 December 2026; SPEC 4.4): the server's figures, and the months it leaves out in its own words.
describe('the allocations question', () => {
  it('shows each moved month in the server’s figures and each month left out in the server’s words', () => {
    render(<MoveAllocationsBar onYes={vi.fn()} onNo={vi.fn()} onCancel={vi.fn()} moves={{
      months: [{ month: '2026-11', changes: [
        { categoryId: 'g', name: 'Groceries', changeCents: -18420 }, { categoryId: 'e', name: 'Eating out', changeCents: 18420 },
      ] }],
      leftOut: [{ month: '2026-10', words: 'October 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.' }],
    }} />);
    const bar = screen.getByRole('alertdialog', { name: MOVE_ALLOCATIONS_TEXT.question });
    expect(bar.textContent).toContain('November 2026: $184.20 from Groceries, $184.20 to Eating out.');
    expect(bar.textContent).toContain('October 2026\'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.');
    // The question itself says the months keep their figures (R26): no second line repeats it.
    expect(bar.textContent).not.toContain('The months moved keep their figures.');
    expect(bar.textContent).not.toContain('Past months keep their figures.');
  });

  it('adds no line about past months keeping their figures when none is left out', () => {
    render(<MoveAllocationsBar onYes={vi.fn()} onNo={vi.fn()} onCancel={vi.fn()} moves={{
      months: [{ month: '2026-11', changes: [{ categoryId: 'g', name: 'Groceries', changeCents: -500 }, { categoryId: 'e', name: 'Eating out', changeCents: 500 }] }],
      leftOut: [],
    }} />);
    const bar = screen.getByRole('alertdialog', { name: MOVE_ALLOCATIONS_TEXT.question });
    expect(bar.textContent).not.toContain('Past months keep their figures.');
    expect(bar.textContent).not.toContain('The months moved keep their figures.');
  });

  it('answers each button once, and the second click of a double click not at all', () => {
    const onYes = vi.fn(), onNo = vi.fn(), onCancel = vi.fn();
    render(<MoveAllocationsBar onYes={onYes} onNo={onNo} onCancel={onCancel} moves={{ months: [], leftOut: [] }} />);
    fireEvent.click(screen.getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.yes }), { detail: 2 });
    expect(onYes).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.yes }));
    fireEvent.click(screen.getByRole('button', { name: MOVE_ALLOCATIONS_TEXT.no }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect([onYes.mock.calls.length, onNo.mock.calls.length, onCancel.mock.calls.length]).toEqual([1, 1, 1]);
  });
});
