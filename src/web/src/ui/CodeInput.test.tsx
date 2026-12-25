import { afterEach, describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { CodeInput } from './CodeInput';

// SPEC 4.45, "The code box": six drawn boxes over ONE real input.

afterEach(() => { cleanup(); });

function One({ onChange, invalid, start = '' }: { onChange?: (v: string) => void; invalid?: boolean; start?: string }) {
  const [v, setV] = useState(start);
  return <><label htmlFor="c">Code</label><CodeInput id="c" value={v} invalid={invalid} onChange={(x) => { onChange?.(x); setV(x); }} /></>;
}
const box = () => screen.getByLabelText('Code') as HTMLInputElement;
const type = (value: string) => fireEvent.change(box(), { target: { value } });
const cells = () => [...document.querySelectorAll('.code6 .cells i')];

describe('the six-digit code box', () => {
  it('is one input, named by its label, that a phone and a password manager can fill; the drawn boxes are hidden from a screen reader', () => {
    render(<One />);
    expect(document.querySelectorAll('input')).toHaveLength(1);
    expect(box().getAttribute('autocomplete')).toBe('one-time-code');
    expect(box().getAttribute('inputmode')).toBe('numeric');
    // A limit on length would cut a pasted "123 456" short.
    expect(box().hasAttribute('maxlength')).toBe(false);
    expect(document.querySelector('.cells')?.getAttribute('aria-hidden')).toBe('true');
    expect(cells()).toHaveLength(6);
  });

  it('draws each digit in its own box and lights the next to fill, the last once full', () => {
    render(<One />);
    expect(cells().findIndex((c) => c.className === 'on')).toBe(0);
    type('123');
    expect(cells().map((c) => c.textContent)).toEqual(['1', '2', '3', '', '', '']);
    expect(cells().findIndex((c) => c.className === 'on')).toBe(3);
    type('123456');
    expect(cells().findIndex((c) => c.className === 'on')).toBe(5);
  });

  it('takes a paste with spaces, drops anything but a digit, and a seventh digit', () => {
    const onChange = vi.fn();
    render(<One onChange={onChange} />);
    type('123 456');
    expect(box().value).toBe('123456');
    type('1234567');
    type('123456x');
    expect(box().value).toBe('123456');
    // Neither changed the code, so neither is told of: a page that sends on the sixth digit sends once.
    expect(onChange.mock.calls).toEqual([['123456']]);
  });

  const paste = (text: string) => fireEvent.paste(box(), { clipboardData: { getData: () => text } });

  it.each([['12'], ['123456']])('a whole code pasted over %s replaces it, whatever is selected', (start) => {
    const onChange = vi.fn();
    render(<One start={start} onChange={onChange} />);
    box().setSelectionRange(1, 2);
    expect(paste('987 654 3')).toBe(false); // nothing is left for the browser to put in as well
    expect(box().value).toBe('987654');
    expect(onChange.mock.calls).toEqual([['987654']]);
    // The same code again is no change.
    paste('987654');
    expect(onChange).toHaveBeenCalledTimes(1);
  });

  it('part of a code is pasted as in any box, and nothing is while a code is on its way', () => {
    const onChange = vi.fn();
    render(<><label htmlFor="r">Sent</label><CodeInput id="r" value="123456" readOnly onChange={onChange} /><One /></>);
    expect(paste('123')).toBe(true);
    fireEvent.paste(screen.getByLabelText('Sent'), { clipboardData: { getData: () => '987654' } });
    expect(onChange).not.toHaveBeenCalled();
  });

  it('a phone or a password manager that writes a whole code replaces the old one, whether it sets the box or types at its end', () => {
    render(<One start="111111" />);
    type('987654');
    expect(box().value).toBe('987654');
    type('987654123456');
    expect(box().value).toBe('123456');
  });

  it('keeps the caret at the end, and leaves a selection alone', () => {
    render(<One start="1234" />);
    box().focus();
    box().setSelectionRange(1, 1);
    fireEvent.select(box());
    expect(box().selectionStart).toBe(4);
    box().setSelectionRange(0, 4);
    fireEvent.select(box());
    expect([box().selectionStart, box().selectionEnd]).toEqual([0, 4]);
  });

  it('says it was refused', () => {
    render(<One invalid />);
    expect(box().getAttribute('aria-invalid')).toBe('true');
  });

  it('its styles are the mock-up’s, line for line', async () => {
    const nodeFs = 'node:fs', nodeProcess = 'node:process';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const process = (await import(/* @vite-ignore */ nodeProcess)) as { cwd(): string };
    const block = (file: string) => /\/\* Two-step sign-in \(SPEC 4\.45\)[\s\S]*?\n\.sf-low [^\n]*\n/.exec(fs.readFileSync(`${process.cwd()}/${file}`, 'utf8').replace(/\r\n/g, '\n'))?.[0];
    const mock = block('../../mockups/assets/dosh.css');
    expect(mock).toBeTruthy();
    expect(block('src/styles/tokens-and-layout.css')).toBe(mock);
    // The input is see-through by its colours: at opacity 0 a password manager may pass over it as hidden.
    expect(mock).not.toMatch(/opacity: 0\b/);
  });
});
