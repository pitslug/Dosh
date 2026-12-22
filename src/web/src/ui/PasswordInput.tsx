import { forwardRef, useCallback, useEffect, useRef, useState, type InputHTMLAttributes, type KeyboardEvent } from 'react';
import { EyeIcon, EyeOffIcon } from './icons';

/**
 * Every box a person types a password into (SPEC 4.44, "Showing a password"): sign-in and first set-up, joining, changing
 * your password, an administrator's new password for someone and a temporary password, and the fresh sign-in proof. It
 * takes every prop of an input but its type, so each box keeps its id, label, autocomplete, focus and handlers.
 *
 * The eye at the right edge is a real button, named "Show password" or "Hide password" with `aria-pressed`. A press with a
 * pointer keeps the focus in the box (the mousedown that would move it is prevented); each box has its own; a box starts
 * hidden whenever it is drawn afresh, and again when its form is sent. Escape on the eye is the box's Escape (it closes a
 * proof or a reset as Escape in the box does). The pasted secrets (the YNAB token, the single sign-on client secret) are not this.
 */
export const PasswordInput = forwardRef<HTMLInputElement, Omit<InputHTMLAttributes<HTMLInputElement>, 'type'>>(
  function PasswordInput(props, ref) {
    const [shown, setShown] = useState(false);
    const name = shown ? 'Hide password' : 'Show password';
    const box = useRef<HTMLInputElement | null>(null);
    const setBox = useCallback((el: HTMLInputElement | null) => {
      box.current = el;
      if (typeof ref === 'function') ref(el);
      else if (ref) ref.current = el;
    }, [ref]);
    // Sending the form hides the password again, whatever the form does next.
    useEffect(() => {
      const form = box.current?.form;
      if (!form) return undefined;
      const hide = () => setShown(false);
      form.addEventListener('submit', hide, true);
      return () => form.removeEventListener('submit', hide, true);
    }, []);
    // The box's own handler reads only the key and stops it going further; its target is the eye here.
    const escape = (e: KeyboardEvent<HTMLButtonElement>) => {
      if (e.key === 'Escape') props.onKeyDown?.(e as unknown as KeyboardEvent<HTMLInputElement>);
    };
    return (
      <span className="pwbox">
        {/* Shown as text, it is still a password: no spelling check or capitals. */}
        <input spellCheck={false} autoCapitalize="none" autoCorrect="off" {...props} ref={setBox} type={shown ? 'text' : 'password'} />
        <button type="button" className="pweye" aria-label={name} title={name} aria-pressed={shown} aria-controls={props.id}
          onMouseDown={(e) => e.preventDefault()} onClick={() => setShown((s) => !s)} onKeyDown={escape}>
          {shown ? <EyeOffIcon /> : <EyeIcon />}
        </button>
      </span>
    );
  },
);
