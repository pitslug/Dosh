import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { ROWS_STEP } from '../../register/allAccounts';

/**
 * How many of an account's rows are drawn (SPEC 4.26): the first 100, and 100 more as the list nears its end. Every row is in
 * `ids`, and everything that acts on the list acts on all of them; only drawing is held back. The row being edited is
 * always drawn, and a row is drawn when it becomes the current one (`cur`, or `placed` by an undo); one the server's order
 * then moves past those drawn is not followed: the row now in its place becomes current, and takes the focus if it had it.
 * Another `view` (the filter or search) starts again at 100.
 */
export function useDrawnRows({ ids, view, cur, placed, editing, scrollRef, setCur }: {
  ids: string[]; view: string; cur: string | null; placed: number; editing: string | null; scrollRef: RefObject<HTMLElement>; setCur: (id: string) => void;
}) {
  const [grown, setGrown] = useState({ view, count: ROWS_STEP });
  // The current row still to be drawn: it may become current a moment before it is in the list.
  const reach = useRef({ cur, placed, view, drawn: true });
  if (reach.current.cur !== cur || reach.current.placed !== placed) reach.current = { cur, placed, view, drawn: false };
  const place = (id: string | null) => (id ? ids.indexOf(id) + 1 : 0);
  const toReach = !reach.current.drawn && reach.current.view === view ? place(cur) : 0;
  if (toReach) reach.current.drawn = true;
  const least = Math.max(place(editing), toReach);
  let count = grown.view === view ? grown.count : ROWS_STEP;
  if (least > count) {
    count = Math.ceil(least / ROWS_STEP) * ROWS_STEP;
    // Kept, so moving back up the list never takes rows away.
    setGrown({ view, count });
  } else if (grown.view !== view) setGrown({ view, count });
  const more = ids.length > count;

  // Where the current row was last drawn. A write (its own tick) can move it past the rows drawn.
  const was = useRef({ cur, view, placed, at: 0 });
  const at = place(cur);
  const sank = at > count && was.current.at > 0 && was.current.cur === cur && was.current.view === view && was.current.placed === placed;
  // Asked before this render takes the row away.
  const hadFocus = sank && !!scrollRef.current?.querySelector('tr.cur')?.contains(document.activeElement);
  const [focusCur, setFocusCur] = useState(0);
  useLayoutEffect(() => {
    const next = sank ? ids[was.current.at - 1] : undefined;
    was.current = { cur, view, placed, at: at <= count ? at : 0 };
    if (!next) return;
    setCur(next);
    if (hadFocus) setFocusCur((n) => n + 1);
  }, [sank, hadFocus, ids, cur, view, placed, at, count, setCur]);
  useLayoutEffect(() => {
    if (focusCur) scrollRef.current?.querySelector<HTMLElement>('tr.cur input[type=checkbox]')?.focus();
  }, [focusCur, scrollRef]);

  const grow = () => {
    const el = scrollRef.current;
    if (more && el && el.scrollHeight > 0 && el.scrollTop + el.clientHeight > el.scrollHeight - 200) setGrown({ view, count: count + ROWS_STEP });
  };
  // After each growth, or other rows, the position is judged again, as a list too short to scroll never scrolls.
  const growRef = useRef(grow);
  growRef.current = grow;
  useEffect(() => { growRef.current(); }, [count, ids.length]);

  // End draws the whole list and goes to its end.
  const [toEnd, setToEnd] = useState(0);
  useLayoutEffect(() => {
    const el = scrollRef.current;
    if (toEnd && el) el.scrollTop = el.scrollHeight;
  }, [toEnd, scrollRef]);
  const drawAll = () => { setGrown({ view, count: Math.max(count, ids.length) }); setToEnd((n) => n + 1); };

  return { count, more, onScroll: grow, drawAll };
}
