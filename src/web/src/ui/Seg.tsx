import { useId } from 'react';

interface SegProps<T extends string> {
  label: string;
  options: readonly (readonly [T, string])[];
  value: T;
  onChange: (value: T) => void;
  className?: string;
  /** Shown but unavailable: greyed, `aria-disabled` (never `disabled`, so the focus stays), a press changes nothing; the words are its title. */
  unavailable?: string;
}

/** A segmented control: a group of toggle buttons, one pressed. */
export function Seg<T extends string>({ label, options, value, onChange, className, unavailable }: SegProps<T>) {
  const off = unavailable !== undefined;
  const why = useId();
  // The words reach each button, so a screen reader on a button hears why it does nothing.
  return (
    <div className={'seg' + (className ? ' ' + className : '')} role="group" aria-label={label}
      aria-disabled={off || undefined} title={unavailable}>
      {options.map(([v, text]) => (
        <button key={v} type="button" aria-pressed={v === value} aria-disabled={off || undefined} title={unavailable}
          aria-describedby={off ? why : undefined} onClick={() => { if (!off) onChange(v); }}>{text}</button>
      ))}
      {off && <span id={why} className="sr-only">{unavailable}</span>}
    </div>
  );
}
