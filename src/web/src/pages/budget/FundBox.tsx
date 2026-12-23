import { useId, useRef, useState, type KeyboardEvent } from 'react';
import { fundChoicesFor, type FundChoice, type FundKey, type FundPick, type FundSource } from '../../budget/fundChoices';
import { formatMoney } from '../../money';
import { AnchoredBox } from '../../ui/AnchoredBox';

/**
 * The Fund box (owner, 3 December 2026): opened from the headline's Fund it when Unallocated does not cover everything
 * underfunded. It offers From Unallocated, each category with spare money (fund from a category, the same day), and All
 * of it. Below zero is never the default: with something unallocated From Unallocated is chosen, otherwise nothing is,
 * and Enter waits for a choice made by arrow or pointer. The choice is held by its key, so a refresh that takes the chosen
 * option away leaves nothing chosen rather than another. One request on confirm.
 */
export function FundBox({ totalCents, fromUnallocatedCents, sources, anchor, onClose, onConfirm, heading }: {
  totalCents: number; fromUnallocatedCents: number;
  /** The box's heading; Fund underfunded's by default. Fund until next pay names its own (owner, 6 December 2026). */
  heading?: string;
  /** Categories with spare money, in display order, from the server's unfiltered data. */
  sources: FundSource[];
  anchor: HTMLElement;
  /** Closes the box; focus goes back to Fund it unless `keepFocus` (a click elsewhere put it there). */
  onClose: (keepFocus?: boolean) => void;
  onConfirm: (pick: FundPick) => void;
}) {
  const id = useId();
  const listRef = useRef<HTMLUListElement>(null);
  const choices = fundChoicesFor(fromUnallocatedCents, sources);
  const [active, setActive] = useState<FundKey | null>(fromUnallocatedCents > 0 ? 'unallocated' : null);
  const chosen = choices.find((c) => c.key === active);
  // Two clicks before a render both see the box open; this ref sees the first.
  const sent = useRef(false);

  function confirm() {
    if (!chosen || sent.current) return;
    sent.current = true;
    onConfirm({ belowZero: chosen.belowZero, source: chosen.source });
  }

  function step(by: 1 | -1) {
    const i = choices.findIndex((c) => c.key === active);
    const next = i < 0 ? 0 : Math.max(0, Math.min(choices.length - 1, i + by));
    const to = choices[next];
    setActive(to?.key ?? null);
    // The list scrolls once it is long (every category holding spare money is a choice): keep the choice in sight, so
    // what Enter will send is never out of view. The option is already drawn; only its highlight moves.
    if (to) document.getElementById(optionId(to))?.scrollIntoView?.({ block: 'nearest' });
  }

  function onListKey(e: KeyboardEvent<HTMLUListElement>) {
    if (e.key === 'ArrowDown') { e.preventDefault(); step(1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); step(-1); }
    else if (e.key === 'Enter') { e.preventDefault(); confirm(); }
  }

  const optionId = (c: FundChoice) => `${id}-o-${c.key.replace(/[^\w-]/g, '-')}`;
  return (
    <AnchoredBox at={anchor} className="fund-box" labelledBy={`${id}-t`} focusFirst={() => listRef.current?.focus()}
      ownButton={() => anchor} onEscape={onClose} onAway={() => onClose(true)}>
      <h2 id={`${id}-t`}>{heading ?? `Fund ${formatMoney(totalCents)} underfunded`}</h2>
      <ul ref={listRef} className="move-list" role="listbox" tabIndex={0} aria-label="Fund from"
        aria-activedescendant={chosen ? optionId(chosen) : undefined} onKeyDown={onListKey}>
        {choices.map((c) => (
          <li key={c.key} id={optionId(c)} role="option" aria-selected={c === chosen}
            onMouseDown={(e) => e.preventDefault()}
            onClick={() => { setActive(c.key); listRef.current?.focus(); }}>
            <span>{c.words}</span>
          </li>
        ))}
      </ul>
      <div className="btnrow">
        {/* aria-disabled, never disabled, so the focus can rest on it while nothing is chosen. */}
        <button type="button" className="btn" aria-disabled={!chosen || undefined}
          onClick={(e) => { if (e.detail > 1) return; confirm(); }}>Fund</button>
        <button type="button" className="btn ghost" onClick={() => onClose()}>Cancel</button>
      </div>
    </AnchoredBox>
  );
}
