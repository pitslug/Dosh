import { Link } from 'react-router-dom';
import { budgetSettingsPath, CATEGORIES_SECTION_ID } from '../../budgets/paths';

/**
 * What every layout shows when the budget has no categories to show: what to do, and a link to the Categories section
 * of Budget settings, where categories are made. `budgetId` is the budget whose figures are on screen.
 */
export function EmptyCategories({ budgetId }: { budgetId: string }) {
  return (
    <div className="emptynote">
      <p>Nothing to budget yet. Add a group, such as Bills or Living, then the categories money goes to.</p>
      <p><Link to={budgetSettingsPath(budgetId, CATEGORIES_SECTION_ID)}>Add groups and categories</Link></p>
    </div>
  );
}
