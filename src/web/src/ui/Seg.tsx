interface SegProps<T extends string> {
  label: string;
  options: readonly (readonly [T, string])[];
  value: T;
  onChange: (value: T) => void;
  className?: string;
}

/** A segmented control: a group of toggle buttons, one pressed. */
export function Seg<T extends string>({ label, options, value, onChange, className }: SegProps<T>) {
  return (
    <div className={'seg' + (className ? ' ' + className : '')} role="group" aria-label={label}>
      {options.map(([v, text]) => (
        <button key={v} type="button" aria-pressed={v === value} onClick={() => onChange(v)}>{text}</button>
      ))}
    </div>
  );
}
