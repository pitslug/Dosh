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
  return (
    <div className={'seg' + (className ? ' ' + className : '')} role="group" aria-label={label}
      aria-disabled={off || undefined} title={unavailable}>
      {options.map(([v, text]) => (
        <button key={v} type="button" aria-pressed={v === value} aria-disabled={off || undefined} onClick={() => { if (!off) onChange(v); }}>{text}</button>
      ))}
    </div>
  );
}
