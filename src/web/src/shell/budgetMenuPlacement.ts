import { createContext } from 'react';

/**
 * Whether the budget menu sits at the top of the page content instead of the side panel: true where the side panel is
 * not beside the page (a phone, or the budget page on a screen narrow enough to hide it). Set by the budget frame.
 */
export const BudgetMenuInPage = createContext(false);
