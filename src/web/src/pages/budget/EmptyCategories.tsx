import { Link } from 'react-router-dom';
import type { EmptyReason } from '../../budget/logic';
import { budgetSettingsPath, CATEGORIES_SECTION_ID } from '../../budgets/paths';

/** What to say, and what the link says, for each reason the page has no category to show. */
const WORDS: Record<EmptyReason, [note: string, link: string]> = {
  noGroups: ['Nothing to budget yet. Add a group, such as Bills or Living, then the categories money goes to.', 'Add groups and categories'],
  noCategories: ['Nothing to budget yet. Add the categories money goes to, in the groups you have.', 'Add categories'],
  allHidden: ['Every category is hidden.', 'Show them in Budget settings'],
};

/**
 * What every layout shows when the budget has no category to show: why, and a link to the Categories section of
 * Budget settings, where categories are made and shown again. `budgetId` is the budget whose figures are on screen;
 * `reason` comes from the server's figures before hidden categories are taken out (`emptyReason`).
 */
export function EmptyCategories({ budgetId, reason }: { budgetId: string; reason: EmptyReason }) {
  const [note, link] = WORDS[reason];
  return (
    <div className="emptynote">
      <p>{note}</p>
      <p><Link to={budgetSettingsPath(budgetId, CATEGORIES_SECTION_ID)}>{link}</Link></p>
    </div>
  );
}
