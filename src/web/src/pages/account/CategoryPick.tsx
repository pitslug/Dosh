import { useEffect, useRef, useState } from 'react';
import type { CategoryGroup } from '../../api/types';
import { findOption, type EntryOption } from '../../register/entry';
import { categorySections } from '../../register/lists';
import { EntryCombo } from './EntryCombo';
import { pickedValue } from './categoryOptions';

interface CategoryPickProps {
  groups: CategoryGroup[];
  /** The answers offered (`pickOptions`): Unallocated and the categories. */
  options: EntryOption[];
  text: string;
  onText: (text: string) => void;
  /** An answer was chosen: its category id, or `UNALLOCATED_OPTION`, and its words. */
  onChoose: (value: string, label: string) => void;
  /** The rows on screen are borrowed while a new read loads: the box may be opened, but an answer does nothing. */
  inert?: boolean;
  /** Choosing writes at once, so only Enter on an answer or a click chooses: Tab leaves the box as it was. */
  atOnce?: boolean;
  'aria-label': string;
  className?: string;
  autoFocus?: boolean;
}

/**
 * A category chosen outside the add and edit row (owner, 1 January 2027): the same list as that row's Category box, so typing
 * finds a category by any part of its name. It was the browser's own drop-down, whose typing only jumps to names that begin
 * with what is typed, and every category's full name begins with its group.
 */
export function CategoryPick({ groups, options, text, onText, onChoose, inert = false, ...rest }: CategoryPickProps) {
  const box = useRef<HTMLInputElement>(null);
  // Words just chosen are selected, so typing again replaces them rather than adding to them.
  const chosen = useRef(false);
  useEffect(() => {
    if (chosen.current && document.activeElement === box.current) box.current?.select();
    chosen.current = false;
  }, [text]);
  function choose(label: string) {
    const value = pickedValue(options, label);
    if (inert || value === null) return;
    // At once when the words were already typed whole (nothing changes then), and after they are drawn when they change.
    box.current?.select();
    chosen.current = true;
    onChoose(value, label);
  }
  return (
    <EntryCombo ref={box} {...rest} placeholder="Choose a category" listLabel="Categories" minWidth={300} ownEnter aria-disabled={inert || undefined}
      value={text} onType={(t) => { chosen.current = false; onText(t); }} onChoose={choose} sections={(q) => categorySections({ groups, options, q })}
      onClick={(e) => { if (findOption(options, text)) e.currentTarget.select(); }}
      onKeyDown={(e) => { if (e.key === 'Enter' && e.repeat) e.preventDefault(); }} />
  );
}

/**
 * The box on a row with no category: choosing gives the row its category at once, so the box holds only what is being typed,
 * and leaving it with something typed, by Tab or a press elsewhere, sends nothing. Its list is drawn at the end of the page, but React hands the list's
 * clicks to the row the box sits in, so they stop here: a click there never opens the row, nor a right-click its menu.
 */
export function RowCategoryPick({ groups, options, onChoose, inert, 'aria-label': label }: Pick<CategoryPickProps, 'groups' | 'options' | 'onChoose' | 'inert' | 'aria-label'>) {
  const [text, setText] = useState('');
  return (
    <span onClick={(e) => e.stopPropagation()} onBlur={() => setText('')}
      onContextMenu={(e) => { if (!e.currentTarget.contains(e.target as Node)) e.stopPropagation(); }}>
      <CategoryPick atOnce className="catpick" aria-label={label} groups={groups} options={options} inert={inert} text={text} onText={setText}
        onChoose={(value, words) => { setText(''); onChoose(value, words); }} />
    </span>
  );
}
