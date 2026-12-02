import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import type { CategoryGroup, CategoryItem } from '../api/types';
import { useCloseOnScroll } from '../pages/account/floating';
import { destinations, matching, usualHighlight, type Destination } from './moveTo';

/**
 * Move to, open for one category or line item (mockups/assets/windows.js): the register's list surface under the row's
 * Move to button, with a box that filters every group and every "Group: Category". Up and Down move the highlight, Enter
 * or a click chooses, Escape or Tab closes it and the focus goes back to the button. The place it is now is shown and
 * cannot be chosen; a click anywhere else, a scroll of the page or a resize closes it.
 */
export function MoveToBox({ groups, item, anchor, onChoose, onClose }: {
  groups: CategoryGroup[]; item: CategoryItem; anchor: () => HTMLElement | null;
  onChoose: (d: Destination) => void; onClose: (refocus: boolean) => void;
}) {
  const pop = useRef<HTMLDivElement>(null);
  const box = useRef<HTMLInputElement>(null);
  const [q, setQ] = useState('');
  // The highlight moved with the arrows; null: the usual one for what is typed.
  const [moved, setMoved] = useState<number | null>(null);
  const list = matching(destinations(groups, item.id), q);
  const active = moved !== null && moved < list.length ? moved : usualHighlight(list, q);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;

  useEffect(() => { box.current?.focus(); }, []);
  useLayoutEffect(() => {
    const p = pop.current, b = anchor();
    if (!p || !b) return;
    const r = b.getBoundingClientRect(), w = p.offsetWidth, h = p.offsetHeight;
    p.style.left = `${Math.max(8, Math.min(r.right - w, innerWidth - w - 8))}px`;
    p.style.top = `${r.bottom + 4 + h > innerHeight - 8 ? Math.max(8, r.top - 4 - h) : r.bottom + 4}px`;
    p.style.visibility = '';
    p.querySelector('[aria-selected="true"]')?.scrollIntoView?.({ block: 'nearest' });
  });
  useCloseOnScroll(true, () => pop.current, () => closeRef.current(false));
  useEffect(() => {
    // A click anywhere else in the window closes it (its own button toggles it).
    const down = (e: MouseEvent) => {
      const t = e.target as Node;
      if (pop.current?.contains(t) || anchor()?.contains(t)) return;
      closeRef.current(false);
    };
    document.addEventListener('mousedown', down, true);
    return () => document.removeEventListener('mousedown', down, true);
    // Once, while open.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const choose = (i: number) => {
    const d = list[i];
    if (!d || d.here) return;
    onChoose(d);
  };

  function keys(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (list.length) setMoved(Math.max(0, Math.min(list.length - 1, active + (e.key === 'ArrowDown' ? 1 : -1))));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      if (!e.repeat) choose(active);
    } else if (e.key === 'Escape' || e.key === 'Tab') {
      e.preventDefault();
      onClose(true);
    }
  }

  const label = `Move ${item.name} to`;
  return (
    <div ref={pop} className="pop list moveto" role="dialog" aria-label={label} style={{ visibility: 'hidden' }}
      onMouseDown={(e) => { if (e.target !== box.current) e.preventDefault(); }}>
      <div className="pfind">
        <input ref={box} id="mt-q" role="combobox" aria-expanded="true" aria-controls="mt-l" aria-autocomplete="list"
          aria-activedescendant={list.length ? `mt-o${active}` : undefined} aria-label={label} placeholder="Type to find a group or category"
          value={q} autoComplete="off" onChange={(e) => { setQ(e.target.value); setMoved(null); }} onKeyDown={keys} />
      </div>
      <div className="pscroll">
        <div className="pnote" role="presentation">A group: it becomes a category there. A category: it becomes a line item under it.</div>
        <div id="mt-l" role="listbox" aria-label="Destinations">
          {list.map((d, i) => (
            <div key={d.categoryId ?? d.groupId} id={`mt-o${i}`} role="option" data-label={d.label} aria-selected={i === active}
              aria-disabled={d.here || undefined} className={'opt ' + (d.kind === 'group' ? 'grp' : 'in1')} onClick={() => choose(i)}>
              <span>{d.label}</span>
              {d.here ? <span className="pwhat">here now</span> : d.hidden ? <span className="pwhat">hidden</span> : null}
            </div>
          ))}
          {!list.length && <div className="pnote" role="presentation">Nothing matches.</div>}
        </div>
      </div>
    </div>
  );
}
