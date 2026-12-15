import { useEffect, useId, useRef, useState, type FocusEvent, type KeyboardEvent } from 'react';
import type { IsoMonth } from '../../api/types';
import { addMonths, isoMonthOf, MONTH_SHORT_NAMES, monthName, monthShortTitle, monthTitle } from '../../dates';
import { useFocusTarget } from '../../ui/useFocusTarget';

const FIRST_YEAR = 1900;
const LAST_YEAR = 2999;

/** Moves for the grid's keys, in months (SPEC 4.30): a month, a row of four, a year. */
const STEPS: Record<string, number> = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -4, ArrowDown: 4, PageUp: -12, PageDown: 12 };

/** A held Enter or Space does nothing: stopping its default stops the click the button would make of it. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
}

const yearOf = (m: IsoMonth) => Number(m.slice(0, 4));
const indexOf = (m: IsoMonth) => Number(m.slice(5, 7)) - 1;

/**
 * The month at the left of the budget page's second row (SPEC 4.30): ‹, the month's short name in a box of fixed width,
 * ›, so neither arrow moves from month to month. While another month than today's is on screen, This month hangs under the
 * name outside the row's flow. The name is a button that opens the month grid. Every step goes through `onMonth`, which
 * changes only the address; it steps from the month asked for (the address), so two quick clicks move two months.
 */
export function MonthLine({ month, current, onMonth }: { month: IsoMonth; current: IsoMonth; onMonth: (m: IsoMonth) => void }) {
  // The grid's year and highlighted month while it is open; null while closed.
  const [pick, setPick] = useState<{ year: number; at: number } | null>(null);
  const focusTo = useFocusTarget();
  const name = useRef<HTMLButtonElement>(null);
  const next = useRef<HTMLButtonElement>(null);
  const box = useRef<HTMLSpanElement>(null);
  const idBase = useId();
  const cellId = (at: number) => `${idBase}m${at}`;

  const close = (refocus: boolean) => {
    setPick(null);
    if (refocus) focusTo(() => name.current);
  };
  const choose = (year: number, at: number) => {
    setPick(null);
    onMonth(isoMonthOf(year, at));
    focusTo(() => name.current);
  };

  // A press outside closes it. The focus goes back to the name only when the press lands on nothing that takes the focus;
  // a press on another control keeps the focus that control takes. Escape closes it wherever the focus is while it is open
  // (on nothing, or on This month), unless something nearer already handled it.
  const open = pick !== null;
  useEffect(() => {
    if (!open) return;
    const down = (e: MouseEvent) => {
      const t = e.target as Element | null;
      if (!t || box.current?.contains(t)) return;
      close(!t.closest('button, a, input, select, textarea, [tabindex]'));
    };
    const escape = (e: globalThis.KeyboardEvent) => {
      if (e.key !== 'Escape' || e.defaultPrevented) return;
      e.preventDefault();
      close(true);
    };
    document.addEventListener('mousedown', down);
    document.addEventListener('keydown', escape);
    return () => { document.removeEventListener('mousedown', down); document.removeEventListener('keydown', escape); };
    // close reads only refs and setters.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  function toggle() {
    if (pick) return close(true);
    const at = indexOf(month);
    setPick({ year: yearOf(month), at });
    focusTo(cellId(at));
  }

  function onGridKey(e: KeyboardEvent<HTMLDivElement>) {
    if (!pick || e.defaultPrevented) return;
    if (e.key === 'Escape') { e.preventDefault(); return close(true); }
    const cell = (e.target as HTMLElement).closest('[data-mp]') as HTMLElement | null;
    if (!cell) return;
    if (e.key === 'Enter' || e.key === ' ') {
      // A held key's repeat chooses nothing; stopping its default stops the click the button would make of it.
      e.preventDefault();
      if (!e.repeat) choose(pick.year, Number(cell.dataset.mp));
      return;
    }
    let { year, at } = pick;
    const step = STEPS[e.key];
    if (step !== undefined) {
      const t = year * 12 + at + step;
      year = Math.floor(t / 12);
      at = ((t % 12) + 12) % 12;
    } else if (e.key === 'Home') at = 0;
    else if (e.key === 'End') at = 11;
    else return;
    e.preventDefault();
    if (year < FIRST_YEAR || year > LAST_YEAR) return;
    setPick({ year, at });
    focusTo(cellId(at));
  }

  // The focus leaving for something outside closes it; focus going nowhere (a press on the box's own padding) does not.
  function onBlur(e: FocusEvent<HTMLSpanElement>) {
    const to = e.relatedTarget;
    if (pick && to instanceof Node && !box.current?.contains(to)) setPick(null);
  }

  function stepYear(d: number) {
    if (!pick) return;
    const year = pick.year + d;
    if (year < FIRST_YEAR || year > LAST_YEAR) return;
    setPick({ ...pick, year });
  }

  const shownYear = yearOf(month), shownAt = indexOf(month);
  const nowYear = yearOf(current), nowAt = indexOf(current);
  return (
    <div className="mline">
      <button type="button" className="mbtn" aria-label="Previous month" title="Previous month" onClick={() => onMonth(addMonths(month, -1))}>‹</button>
      <span className="mname" ref={box} onBlur={onBlur}>
        <h1 aria-live="polite">
          <button type="button" className="mpick" ref={name} aria-haspopup="dialog" aria-expanded={open} title="Choose a month"
            onKeyDown={(e) => {
              if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
              else if (e.key === 'Escape' && pick) { e.preventDefault(); close(true); }
            }}
            onClick={(e) => { if (e.detail > 1) return; toggle(); }}>
            <span aria-hidden="true">{monthShortTitle(month)}</span><span className="sr-only">{monthTitle(month)}</span>
          </button>
        </h1>
        {month !== current && (
          <button type="button" className="linkbtn" onClick={() => { onMonth(current); focusTo(() => next.current); }}>This month</button>
        )}
        {pick && (
          // A press on a part that takes no focus (the year's figure, the padding) leaves the focus where it was, so the
          // grid's keys still work.
          <div className="mpop" role="dialog" aria-label="Choose a month" onKeyDown={onGridKey}
            onMouseDown={(e) => { if (!(e.target as Element).closest('button')) e.preventDefault(); }}>
            <div className="mpyear">
              <button type="button" className="mbtn" aria-label="Previous year" title="Previous year" aria-disabled={pick.year <= FIRST_YEAR || undefined}
                onKeyDown={holdRepeat} onClick={() => stepYear(-1)}>‹</button>
              <b aria-live="polite">{pick.year}</b>
              <button type="button" className="mbtn" aria-label="Next year" title="Next year" aria-disabled={pick.year >= LAST_YEAR || undefined}
                onKeyDown={holdRepeat} onClick={() => stepYear(1)}>›</button>
            </div>
            <div className="mpgrid">
              {MONTH_SHORT_NAMES.map((short, m) => (
                <button key={m} type="button" id={cellId(m)} data-mp={m} tabIndex={m === pick.at ? 0 : -1}
                  aria-pressed={pick.year === shownYear && m === shownAt}
                  aria-current={pick.year === nowYear && m === nowAt ? 'date' : undefined}
                  aria-label={`${monthName(isoMonthOf(pick.year, m))} ${pick.year}`}
                  onClick={(e) => { if (e.detail > 1) return; choose(pick.year, m); }}>{short}</button>
              ))}
            </div>
          </div>
        )}
      </span>
      <button type="button" className="mbtn" ref={next} aria-label="Next month" title="Next month" onClick={() => onMonth(addMonths(month, 1))}>›</button>
    </div>
  );
}
