import { createContext, useContext } from 'react';

/**
 * Opening the account dialog from a page of the budget: the frame holds the one dialog (`BudgetFrame`), which the side
 * panel and a page open alike.
 */
export const EditAccount = createContext<(id: string) => void>(() => undefined);
export const useEditAccount = () => useContext(EditAccount);
