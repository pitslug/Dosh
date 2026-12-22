import { render, screen } from '@testing-library/react';
import { T } from './parts';

// React Native for Web has no `adjustsFontSizeToFit`: a long figure would end in an ellipsis (docs/SPEC.md 4.44).
const room = { box: 200 };
beforeEach(() => {
  room.box = 200;
  // A drawn figure ten times as wide as its size, in a box of `room.box`.
  jest.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(() => room.box);
  jest.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockImplementation(function (this: HTMLElement) { return Math.max(room.box, parseFloat(this.style.fontSize) * 10); });
});
afterEach(() => jest.restoreAllMocks());
const size = (words: string) => screen.getByText(words).style.fontSize;

it('makes a figure smaller until the whole of it fits', () => {
  render(<T size={42} adjustsFontSizeToFit numberOfLines={1}>$1,234,567.00</T>);
  expect(size('$1,234,567.00')).toBe('20px');
});
it('gives it back its size when there is room', () => {
  const { rerender } = render(<T size={42} adjustsFontSizeToFit numberOfLines={1}>$10.00</T>);
  room.box = 500;
  rerender(<T size={42} adjustsFontSizeToFit numberOfLines={1}>$10.00</T>);
  expect(size('$10.00')).toBe('42px');
});
it('leaves other words alone', () => {
  render(<T size={42} numberOfLines={1}>Household</T>);
  expect(size('Household')).toBe('42px');
});
