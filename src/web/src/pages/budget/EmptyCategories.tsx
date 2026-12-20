import type { EmptyReason } from '../../budget/logic';
import { useMayEdit } from '../../budgets/access';
import { useOpenWindow } from '../../windows/BudgetWindows';

/** What to say, and what the opener says, for each reason the page has no category to show. */
const WORDS: Record<EmptyReason, [note: string, link: string]> = {
  noGroups: ['No categories yet.', 'Add groups and categories'],
  noCategories: ['No categories yet.', 'Add categories'],
  allHidden: ['Every category is hidden.', 'Show them in Categories'],
};

/**
 * What every layout shows when the budget has no category to show: why, and an opener for the Categories window, where
 * categories are made and shown again (owner, 2 December 2026). `reason` comes from the server's figures before hidden
 * categories are taken out (`emptyReason`). Someone who may not change the budget gets the note alone (SPEC 4.39).
 */
export function EmptyCategories({ reason }: { reason: EmptyReason }) {
  const [note, link] = WORDS[reason];
  const openWindow = useOpenWindow();
  const mayEdit = useMayEdit();
  return (
    <div className="emptynote">
      <p>{note}</p>
      {mayEdit && <p><button type="button" className="linkbtn" aria-haspopup="dialog" onClick={(e) => openWindow({ kind: 'categories', back: e.currentTarget })}>{link}</button></p>}
    </div>
  );
}
