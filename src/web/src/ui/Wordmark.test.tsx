import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { Wordmark } from './Wordmark';

describe('Wordmark', () => {
  it('draws the mark in place of the first letter when the name begins with D, and still reads as the whole name', () => {
    const { container } = render(<Wordmark name="Dosh" />);
    expect(container.querySelector('svg.wm-d')).not.toBeNull();
    // What is on screen is the mark followed by the rest of the name.
    expect(container.querySelector('[aria-hidden="true"]:not(svg)')?.textContent).toBe('osh');
    // What a screen reader hears, and what a text search finds, is the whole name.
    expect(screen.getByText('Dosh').className).toBe('sr-only');
  });

  it('does the same for a lower-case d', () => {
    const { container } = render(<Wordmark name="dollars" />);
    expect(container.querySelector('svg.wm-d')).not.toBeNull();
    expect(screen.getByText('dollars').className).toBe('sr-only');
  });

  it('shows any other name as plain text with no mark, since the mark is a D', () => {
    const { container } = render(<Wordmark name="Household money" />);
    expect(container.querySelector('svg')).toBeNull();
    expect(container.textContent).toBe('Household money');
  });

  it('shows nothing for an empty name', () => {
    const { container } = render(<Wordmark name="" />);
    expect(container.textContent).toBe('');
    expect(container.querySelector('svg')).toBeNull();
  });
});
