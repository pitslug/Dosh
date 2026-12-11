import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render } from '@testing-library/react';
import { SimChart } from './SimChart';
import { pointAt } from './pointAt';

afterEach(() => cleanup());

const points = [{ date: '2027-01-01', v: 10_000 }, { date: '2027-03-01', v: 5_000 }];

describe('the chart’s hover tip', () => {
  it('is titled with the date of the point whose figures it shows, not the date under the pointer', () => {
    const { container } = render(
      <SimChart label="Test" height={200} lines={[{ points, value: (p) => p.v, color: 'red' }]}
        tip={(iso) => { const p = pointAt(points, iso); return p ? { date: p.date, rows: [['Figure', String(p.v)]] } : null; }} />,
    );
    const svg = container.querySelector('svg');
    if (!svg) throw new Error('no chart');
    // The svg drawn at its own size from the left edge, so a client x is a chart x (the default width is 720).
    vi.spyOn(svg, 'getBoundingClientRect').mockReturnValue({ left: 0, top: 0, width: 720, height: 200, right: 720, bottom: 200, x: 0, y: 0, toJSON: () => ({}) });
    const hit = container.querySelector('rect.hit');
    if (!hit) throw new Error('no hit area');
    // Halfway: about 30 January, whose point on or after is 1 March.
    fireEvent.mouseMove(hit, { clientX: 56 + 646 / 2, clientY: 50 });
    const tip = container.querySelector('.simtip');
    expect(tip?.querySelector('.t')?.textContent).toBe('Mar 2027');
    expect(tip?.textContent).toContain('5000');
  });
});
