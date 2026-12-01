import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import type { BudgetCategory } from '../../api/types';
import { formatMoney } from '../../money';
import { AllocCell } from './AllocCell';
import type { Allocate } from './useAllocate';

const groceries = { id: 'groceries', name: 'Groceries', items: [], figures: { allocatedCents: 160000 } } as unknown as BudgetCategory;
const allocate = (editing: string | null): Allocate => ({
  target: { budgetId: 'b-home', month: '2026-12', scale: 'month', mode: 'now' },
  editing, setEditing: vi.fn(), commit: vi.fn(), setTo: vi.fn(), mayAllocate: () => true,
});

afterEach(cleanup);

describe('the allocation box', () => {
  it('lies over the figure it replaces, which stays unseen and unread so the cell keeps its size', () => {
    render(<AllocCell category={groceries} where="row" allocate={allocate('row:groceries')} />);
    const box = screen.getByRole('textbox', { name: /^Allocated for Groceries/ });
    const holder = box.parentElement as HTMLElement;
    // The same box as the figure's button, so the cell is the same width and height while typing.
    expect(holder.classList.contains('edit')).toBe(true);
    expect(holder.classList.contains('alloc-box')).toBe(true);
    const figure = holder.querySelector('.alloc-fig') as HTMLElement;
    expect(figure.textContent).toBe(formatMoney(160000));
    expect(figure.getAttribute('aria-hidden')).toBe('true');
  });

  it('shows the figure as a button with the same box when not typing', () => {
    render(<AllocCell category={groceries} where="row" allocate={allocate(null)} />);
    const button = screen.getByRole('button', { name: /^Allocated for Groceries, / });
    expect(button.classList.contains('edit')).toBe(true);
    expect(button.textContent).toBe(formatMoney(160000));
  });
});
