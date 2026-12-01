import {
  forwardRef, useId, useImperativeHandle, useLayoutEffect, useRef, useState,
  type ChangeEvent, type InputHTMLAttributes, type KeyboardEvent, type MouseEvent,
} from 'react';
import { createPortal } from 'react-dom';
import {
  calendarWeeks, FIRST_DATE, LAST_DATE, monthYear, numericDate, parseDateEntry, parseIso, shiftMonthKeepingDay, stepDay, toIso,
} from '../../dates';
import { placeUnder, useCloseOnScroll } from './floating';

const WEEK = [['Mo', 'Monday'], ['Tu', 'Tuesday'], ['We', 'Wednesday'], ['Th', 'Thursday'], ['Fr', 'Friday'], ['Sa', 'Saturday'], ['Su', 'Sunday']] as const;
const within = (d: Date): Date => { const iso = toIso(d); return iso < FIRST_DATE ? parseIso(FIRST_DATE) : iso > LAST_DATE ? parseIso(LAST_DATE) : d; };

export interface DateBoxProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange' | 'role'> {
  /** The box's text, dd/mm/yyyy as the register shows dates. */
  value: string;
  onType: (value: string) => void;
  /** A day was taken from the calendar (Enter or a click): the row moves on to Payee. */
  onPicked: () => void;
  /** Today, for a day typed without its year and the calendar's mark. */
  today: Date;
}

/**
 * The register's Date box (owner, 1 December 2026; mockups/register.html): a text box (dd/mm/yyyy, or dd/mm in today's
 * year) with the register's own calendar, Monday first, which opens when the box gets the focus. Left and Right move a
 * day, Up and Down a week, Page Up and Page Down a month; Enter or a click takes the day and moves to Payee; Escape closes
 * it and Down opens it again. + and - step the date a day, whether they come as keys or as typed characters. The box
 * keeps the focus, and the calendar's day under the keyboard is its `aria-activedescendant`. Only the picker does date
 * arithmetic; the row reads the text with `parseDateEntry`.
 */
export const DateBox = forwardRef<HTMLInputElement, DateBoxProps>(function DateBox(
  { value, onType, onPicked, today, onFocus, onBlur, onKeyDown, ...rest }, ref,
) {
  const id = useId();
  const calId = `${id}-cal`;
  const box = useRef<HTMLInputElement>(null);
  const pop = useRef<HTMLDivElement>(null);
  useImperativeHandle(ref, () => box.current as HTMLInputElement);
  const [open, setOpen] = useState(false);
  // The day under the keyboard; the calendar shows its month.
  const [act, setAct] = useState<Date>(today);
  const chosen = parseDateEntry(value, today);
  const dayId = (iso: string) => `${id}-d${iso}`;

  const start = () => { setAct(chosen ? parseIso(chosen) : today); setOpen(true); };
  const close = () => setOpen(false);
  const move = (d: Date) => setAct(within(d));
  const pick = (d: Date) => { onType(numericDate(within(d))); close(); onPicked(); };
  const step = (n: number) => {
    const next = stepDay(chosen ?? toIso(today), n);
    onType(numericDate(next));
    setAct(parseIso(next));
  };

  useLayoutEffect(() => { if (open && box.current && pop.current) placeUnder(box.current, pop.current, null); });
  useCloseOnScroll(open, () => pop.current, close);

  function keys(e: KeyboardEvent<HTMLInputElement>) {
    onKeyDown?.(e);
    if (e.defaultPrevented) return;
    const plain = !e.ctrlKey && !e.metaKey && !e.altKey;
    if ((e.key === '+' || e.key === '-') && plain) { e.preventDefault(); step(e.key === '+' ? 1 : -1); return; }
    if (!open) {
      if (e.key === 'ArrowDown' && plain) { e.preventDefault(); start(); }
      return;
    }
    const days = ({ ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 } as Record<string, number>)[e.key];
    if (days !== undefined) move(parseIso(stepDay(toIso(act), days)));
    else if (e.key === 'PageUp' || e.key === 'PageDown') move(shiftMonthKeepingDay(act, e.key === 'PageUp' ? -1 : 1));
    else if (e.key === 'Enter' && plain) pick(act);
    else if (e.key === 'Escape') close();
    else { if (e.key === 'Tab') close(); return; }
    e.preventDefault();
  }

  function typed(e: ChangeEvent<HTMLInputElement>) {
    // + or - that reached the box as text (an on-screen keyboard sends no key) steps the day, as the keys do.
    const native = e.nativeEvent as InputEvent;
    if (native.inputType === 'insertText' && (native.data === '+' || native.data === '-')) {
      const at = Math.max(0, (e.target.selectionStart ?? e.target.value.length) - 1);
      const without = e.target.value.slice(0, at) + e.target.value.slice(at + 1);
      e.target.value = without;
      const base = parseDateEntry(without, today) ?? toIso(today);
      const next = stepDay(base, native.data === '+' ? 1 : -1);
      onType(numericDate(next));
      setAct(parseIso(next));
      return;
    }
    onType(e.target.value);
    const d = parseDateEntry(e.target.value, today);
    if (d) setAct(parseIso(d));
  }

  const view = new Date(act.getFullYear(), act.getMonth(), 1);
  const calendar = open && createPortal(
    <div ref={pop} id={calId} className="pop cal" role="dialog" aria-label="Choose a date" onMouseDown={(e: MouseEvent) => e.preventDefault()}>
      <div className="calhead">
        <button type="button" tabIndex={-1} aria-label="Previous month" onClick={() => move(shiftMonthKeepingDay(act, -1))}>‹</button>
        <b id={`${id}-title`}>{monthYear(view)}</b>
        <button type="button" tabIndex={-1} aria-label="Next month" onClick={() => move(shiftMonthKeepingDay(act, 1))}>›</button>
      </div>
      <table role="grid" aria-labelledby={`${id}-title`}>
        <thead><tr>{WEEK.map(([s, l]) => <th key={s} scope="col" abbr={l}>{s}</th>)}</tr></thead>
        <tbody>
          {calendarWeeks(view).map((week) => (
            <tr key={toIso(week[0] ?? view)}>
              {week.map((d) => {
                const iso = toIso(d);
                const cls = [d.getMonth() !== view.getMonth() && 'out', iso === toIso(act) && 'act'].filter(Boolean).join(' ');
                return (
                  <td key={iso} id={dayId(iso)} role="gridcell" data-day={iso} className={cls || undefined} aria-selected={iso === chosen}
                    aria-current={iso === toIso(today) ? 'date' : undefined} onClick={() => pick(d)}>{d.getDate()}</td>
                );
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>,
    document.body,
  );

  return (
    <>
      <input ref={box} type="text" autoComplete="off" {...rest} role="combobox" aria-haspopup="dialog" aria-expanded={open}
        aria-controls={open ? calId : undefined} aria-activedescendant={open ? dayId(toIso(act)) : undefined}
        value={value} onChange={typed}
        onFocus={(e) => { onFocus?.(e); start(); }}
        onBlur={(e) => { onBlur?.(e); close(); }}
        onKeyDown={keys} />
      {calendar}
    </>
  );
});
