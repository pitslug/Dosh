import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { PasswordInput } from './PasswordInput';

// SPEC 4.44, "Showing a password": every box a person types a password into has an eye at its right edge.

afterEach(() => { cleanup(); });

function Two() {
  const [a, setA] = useState('');
  return (
    <form>
      <label htmlFor="one">New password</label>
      <PasswordInput id="one" autoComplete="new-password" value={a} onChange={(e) => setA(e.target.value)} />
      <label htmlFor="two">Password again</label>
      <PasswordInput id="two" name="two" autoComplete="new-password" />
    </form>
  );
}

const box = (label: string) => screen.getByLabelText(label) as HTMLInputElement;
const eyeOf = (input: HTMLElement) => {
  const eye = input.parentElement?.querySelector('button');
  if (!eye) throw new Error('no eye beside the box');
  return eye;
};

describe('the show-password eye', () => {
  it('starts hidden, a real button named Show password and not pressed', () => {
    render(<Two />);
    const input = box('New password');
    expect(input.type).toBe('password');
    const eye = eyeOf(input);
    expect(eye.getAttribute('type')).toBe('button');
    expect(eye.getAttribute('aria-pressed')).toBe('false');
    expect(screen.getAllByRole('button', { name: 'Show password' })).toHaveLength(2);
  });

  it('shows the password as text, then hides it again, its name and pressed state following', () => {
    render(<Two />);
    const input = box('New password');
    fireEvent.change(input, { target: { value: 'correct horse' } });
    const eye = eyeOf(input);
    fireEvent.click(eye);
    expect(input.type).toBe('text');
    expect(input.value).toBe('correct horse');
    expect(eye.getAttribute('aria-pressed')).toBe('true');
    expect(eye.getAttribute('aria-label')).toBe('Hide password');
    fireEvent.click(eye);
    expect(input.type).toBe('password');
    expect(eye.getAttribute('aria-pressed')).toBe('false');
    expect(eye.getAttribute('aria-label')).toBe('Show password');
  });

  it('keeps the focus in the box when pressed with a pointer', () => {
    render(<Two />);
    const input = box('New password');
    input.focus();
    const eye = eyeOf(input);
    // A press's mousedown is what moves the focus; the eye prevents it.
    expect(fireEvent.mouseDown(eye)).toBe(false);
    fireEvent.click(eye);
    expect(document.activeElement).toBe(input);
  });

  it('gives each box its own eye', () => {
    render(<Two />);
    fireEvent.click(eyeOf(box('Password again')));
    expect(box('Password again').type).toBe('text');
    expect(box('New password').type).toBe('password');
  });

  it('never submits the form it sits in', () => {
    render(<Two />);
    expect(eyeOf(box('New password')).closest('form')).not.toBeNull();
    expect(eyeOf(box('New password')).getAttribute('type')).toBe('button');
  });

  it('starts hidden again whenever the box is drawn afresh', () => {
    const { unmount } = render(<Two />);
    fireEvent.click(eyeOf(box('New password')));
    expect(box('New password').type).toBe('text');
    unmount();
    render(<Two />);
    expect(box('New password').type).toBe('password');
  });

  it('keeps the box’s id, name, label and autocomplete', () => {
    render(<Two />);
    const input = box('Password again');
    expect(input.id).toBe('two');
    expect(input.name).toBe('two');
    expect(input.getAttribute('autocomplete')).toBe('new-password');
  });
});

// Every password box goes through PasswordInput. The two pasted secrets keep no eye: the YNAB token (an uncontrolled
// field read when a button is pressed) and the single sign-on client secret.
const sources = import.meta.glob<string>(['../**/*.tsx', '!../**/*.test.tsx'], { query: '?raw', import: 'default', eager: true });
const SECRETS = ['../pages/budgetSettings/YnabImport.tsx', '../pages/settings/SsoSection.tsx'];

describe('every password box is a PasswordInput', () => {
  it('has no other type="password" in the client but the two pasted secrets', () => {
    const found = Object.entries(sources)
      .filter(([file]) => file !== '../ui/PasswordInput.tsx')
      .filter(([, text]) => /type=["{']+password/.test(text))
      .map(([file]) => file);
    expect(found.sort()).toEqual([...SECRETS].sort());
  });

  it.each([
    ['../pages/SignInPage.tsx'], ['../pages/JoinPage.tsx'], ['../pages/settings/PersonPanels.tsx'], ['../shell/FreshSignIn.tsx'],
  ])('%s uses it', (file) => {
    expect(sources[file]).toBeDefined();
    expect(sources[file]).toContain('<PasswordInput');
  });

  it('still finds the two secrets, so the check above reads what it means to', () => {
    for (const f of SECRETS) expect(sources[f]).toMatch(/type="password"/);
  });
});
