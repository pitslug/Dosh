import { useState, type ClipboardEvent, type SyntheticEvent } from 'react';
import { useFocusTarget } from './useFocusTarget';

const LENGTH = 6;
const digitsOf = (text: string) => text.replace(/\D/g, '');
/** The code after a change: at most six digits. A whole code written at the end of the old one takes its place. */
function codeAfter(text: string, old: string): string {
  const digits = digitsOf(text);
  const added = digits.startsWith(old) ? digits.slice(old.length) : '';
  return (added.length >= LENGTH ? added : digits).slice(0, LENGTH);
}
const PLACES = [0, 1, 2, 3, 4, 5];

interface BoxProps {
  id: string;
  value: string;
  onChange: (value: string) => void;
  /** The code last sent was refused: the box is drawn red and says so. */
  invalid?: boolean;
  /** The element holding the refusal's words. */
  describedBy?: string;
  /** While a code is on its way: the box keeps the focus and takes no typing. */
  readOnly?: boolean;
}

/**
 * The six-digit code from an authenticator app (SPEC 4.45): six drawn boxes over ONE real input, never six inputs, so a
 * paste, a password manager, a phone's own filling in, Backspace and a screen reader work as in any box. Anything but a
 * digit is dropped, and a seventh. A whole code pasted or filled in replaces what was there, never joins it. `onChange` runs only when the code changes, so a page that sends on the sixth digit
 * sends once for each code typed. No `maxLength`: it would cut a pasted "123 456" short.
 */
export function CodeInput({ id, value, onChange, invalid, describedBy, readOnly }: BoxProps) {
  /** The caret stays at the end, since the text itself is not seen; a selection (Ctrl+A) is left alone. */
  function keepAtEnd(e: SyntheticEvent<HTMLInputElement>) {
    const box = e.currentTarget, end = box.value.length;
    if (box.selectionStart === box.selectionEnd && box.selectionStart !== end) box.setSelectionRange(end, end);
  }
  function change(code: string) { if (code !== value) onChange(code); }
  function paste(e: ClipboardEvent<HTMLInputElement>) {
    const digits = digitsOf(e.clipboardData.getData('text'));
    if (readOnly || digits.length < LENGTH) return;
    e.preventDefault();
    change(digits.slice(0, LENGTH));
  }
  return (
    <span className="code6">
      <input id={id} type="text" inputMode="numeric" autoComplete="one-time-code" value={value} readOnly={readOnly}
        aria-invalid={invalid || undefined} aria-describedby={describedBy} onSelect={keepAtEnd} onPaste={paste}
        onChange={(e) => change(codeAfter(e.target.value, value))} />
      <span className="cells" aria-hidden="true">
        {PLACES.map((i) => <i key={i} className={i === Math.min(value.length, 5) ? 'on' : ''}>{value[i] ?? ''}</i>)}
      </span>
    </span>
  );
}

/** The box for whichever kind of code is being typed: a backup code has letters, so it goes in one plain box. */
export function CodeBox({ backup, ...box }: BoxProps & { backup: boolean }) {
  if (!backup) return <CodeInput {...box} />;
  return (
    <input id={box.id} type="text" className="codebox" autoComplete="off" autoCapitalize="none" autoCorrect="off" spellCheck={false} maxLength={24}
      value={box.value} readOnly={box.readOnly} aria-invalid={box.invalid || undefined} aria-describedby={box.describedBy}
      onChange={(e) => box.onChange(e.target.value)} />
  );
}

/** The link beside every code box that swaps the two kinds. */
export function SwapCode({ backup, onSwap, disabled }: { backup: boolean; onSwap: () => void; disabled?: boolean }) {
  return <button type="button" className="linkbtn" disabled={disabled} onClick={onSwap}>{backup ? 'Use your authenticator app' : 'Use a backup code'}</button>;
}

/** A labelled code box with its link, for every form that asks for a code beside something else. Swapping empties it. */
export function CodeField(box: BoxProps) {
  const [backup, setBackup] = useState(false);
  const focusTo = useFocusTarget();
  return (
    <div className="field sm">
      <label htmlFor={box.id}>{backup ? 'Backup code' : 'Code from your authenticator app'}</label>
      <CodeBox {...box} backup={backup} />
      <div style={{ marginTop: 4 }}><SwapCode backup={backup} onSwap={() => { setBackup(!backup); box.onChange(''); focusTo(box.id); }} /></div>
    </div>
  );
}
