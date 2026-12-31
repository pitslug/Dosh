import {
  forwardRef, useId, useImperativeHandle, useLayoutEffect, useRef, useState,
  type ChangeEvent, type InputHTMLAttributes, type KeyboardEvent, type MouseEvent,
} from 'react';
import { createPortal } from 'react-dom';
import {
  calendarWeeks, FIRST_DATE, isCompleteDateEntry, LAST_DATE, monthYear, numericDate, parseDateEntry, parseIso, shiftMonthKeepingDay, stepDay, toIso,
} from '../../dates';
import type { IsoDate } from '../../api/types';
import { placeUnder, useCloseOnScroll } from '../../ui/floating';

const WEEK = [['Mo', 'Monday'], ['Tu', 'Tuesday'], ['We', 'Wednesday'], ['Th', 'Thursday'], ['Fr', 'Friday'], ['Sa', 'Saturday'], ['Su', 'Sunday']] as const;
const within = (d: Date): Date => { const iso = toIso(d); return iso < FIRST_DATE ? parseIso(FIRST_DATE) : iso > LAST_DATE ? parseIso(LAST_DATE) : d; };

export interface DateBoxProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange' | 'role'> {
  /** The box's text, dd/mm/yyyy as the register shows dates. */
  value: string;
  onType: (value: string) => void;
  /** A day was taken from the calendar (Enter or a click): the row moves on to Payee. */
  onPicked: () => void;
  /** Enter met text the box cannot read: the row says so, and the focus and the text stay. */
  onUnreadable: () => void;
  /** Outside the edit row: Enter is this box's own, so it never answers a question in the bar above the list, and takes the date typed. */
  ownEnter?: boolean;
  /** Today, for a day typed without its year and the calendar's mark. */
  today: Date;
}

/**
 * The register's Date box (owner, 1 December 2026; mockups/register.html): a text box (dd/mm/yyyy, or dd/mm in today's
 * year) with the register's own calendar, Monday first, which opens when the box gets the focus. Left and Right move a
 * day, Up and Down a week, Page Up and Page Down a month; Enter or a click takes the day and moves to Payee; Escape closes
 * it and Down opens it again. Enter takes the calendar's day only when it reflects the box (the box is empty, or its whole
 * text reads as that day) or an arrow, Page key or click moved it there since the text was last edited; text the box
 * cannot read is refused (`onUnreadable`) and never replaced. An empty box takes today on Enter, open or closed. + and - step the date a day, as keys or as typed
 * characters, only while the box is empty or holds a whole date (`isCompleteDateEntry`); otherwise they are typed. The box
 * keeps the focus, and the calendar's day under the keyboard is its `aria-activedescendant`. Only the picker does date
 * arithmetic; the row reads the text with `parseDateEntry`.
 */
export const DateBox = forwardRef<HTMLInputElement, DateBoxProps>(function DateBox(
  { value, onType, onPicked, onUnreadable, today, ownEnter = false, onFocus, onBlur, onKeyDown, ...rest }, ref,
) {
  const id = useId();
  const calId = `${id}-cal`;
  const box = useRef<HTMLInputElement>(null);
  const pop = useRef<HTMLDivElement>(null);
  useImperativeHandle(ref, () => box.current as HTMLInputElement);
  const [open, setOpen] = useState(false);
  // The day under the keyboard; the calendar shows its month.
  const [act, setAct] = useState<Date>(today);
  // Whether an arrow, Page key or click moved the calendar's day since the text was last edited: Enter may then take it.
  const [pointed, setPointed] = useState(false);
  const chosen = parseDateEntry(value, today);
  const dayId = (iso: string) => `${id}-d${iso}`;
  // + and - step only an empty box or a whole date; anything else is still being typed.
  const steps = (text: string) => !text.trim() || isCompleteDateEntry(text, today);

  // Read-only (its row is being saved), it neither opens nor takes a day.
  const readOnly = !!rest.readOnly;
  const start = () => { if (readOnly) return; setAct(chosen ? parseIso(chosen) : today); setPointed(false); setOpen(true); };
  const close = () => setOpen(false);
  const move = (d: Date) => { if (readOnly) return; setAct(within(d)); setPointed(true); };
  const pick = (d: Date) => { if (readOnly) return; onType(numericDate(within(d))); close(); onPicked(); };
  const step = (base: IsoDate | null, n: number) => {
    if (readOnly) return;
    const next = stepDay(base ?? toIso(today), n);
    onType(numericDate(next));
    setAct(parseIso(next));
    setPointed(false);
  };
  /** Enter: the calendar's day when it reflects the box or was pointed at; otherwise the box's text is refused. */
  const enter = () => {
    if (pointed || (open && !value.trim())) return pick(act);
    if (chosen && chosen === toIso(act)) return pick(act);
    if (!chosen) return onUnreadable();
    // Readable text the calendar has not caught up with (it always has, as typing moves it): take the text's own day.
    pick(parseIso(chosen));
  };

  useLayoutEffect(() => { if (open && box.current && pop.current) placeUnder(box.current, pop.current, null); });
  useCloseOnScroll(open, () => pop.current, close);

  function keys(e: KeyboardEvent<HTMLInputElement>) {
    onKeyDown?.(e);
    if (e.defaultPrevented) return;
    const plain = !e.ctrlKey && !e.metaKey && !e.altKey;
    if ((e.key === '+' || e.key === '-') && plain) {
      if (steps(value)) { e.preventDefault(); step(chosen, e.key === '+' ? 1 : -1); }
      return;
    }
    if (!open) {
      if (e.key === 'ArrowDown' && plain) { e.preventDefault(); start(); }
      // With the calendar closed, Enter on a date it can read moves on as Tab does (the row's key); text it cannot read stays.
      // An empty box takes today, as it does with the calendar open (where today is the day it marks), and moves to Payee.
      else if (e.key === 'Enter' && plain && !e.shiftKey && !value.trim()) { e.preventDefault(); if (!e.repeat) pick(today); }
      else if (e.key === 'Enter' && plain && !e.shiftKey && !chosen) { e.preventDefault(); onUnreadable(); }
      else if (e.key === 'Enter' && ownEnter) { e.preventDefault(); if (!e.repeat && plain && !e.shiftKey) enter(); }
      return;
    }
    const days = ({ ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 } as Record<string, number>)[e.key];
    if (days !== undefined) move(parseIso(stepDay(toIso(act), days)));
    else if (e.key === 'PageUp' || e.key === 'PageDown') move(shiftMonthKeepingDay(act, e.key === 'PageUp' ? -1 : 1));
    else if (e.key === 'Enter' && plain) enter();
    else if (e.key === 'Escape') close();
    else { if (e.key === 'Tab') close(); return; }
    e.preventDefault();
  }

  function typed(e: ChangeEvent<HTMLInputElement>) {
    if (readOnly) return;
    // + or - that reached the box as text (an on-screen keyboard sends no key) steps the day, as the keys do, when the
    // text without it is empty or a whole date; otherwise it is a character typed (28-11-2026).
    const native = e.nativeEvent as InputEvent;
    if (native.inputType === 'insertText' && (native.data === '+' || native.data === '-')) {
      const at = Math.max(0, (e.target.selectionStart ?? e.target.value.length) - 1);
      const without = e.target.value.slice(0, at) + e.target.value.slice(at + 1);
      if (steps(without)) {
        e.target.value = without;
        step(parseDateEntry(without, today), native.data === '+' ? 1 : -1);
        return;
      }
    }
    onType(e.target.value);
    setPointed(false);
    // The calendar follows text it can read; an emptied box goes back to today. Text it cannot read leaves it alone.
    const d = parseDateEntry(e.target.value, today);
    if (d) setAct(parseIso(d));
    else if (!e.target.value.trim()) setAct(today);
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
