import { createContext, useContext } from 'react';

/**
 * Opening the account dialog from a page of the budget or a window: the frame holds the one dialog (`BudgetFrame`), which the
 * side panel, a page and the Accounts window open alike. `closed` runs after the dialog has closed and given the focus back,
 * for an opener whose control a write in the dialog may have moved (the Accounts window's Edit… after a close or reopen).
 */
export const EditAccount = createContext<(id: string, closed?: () => void) => void>(() => undefined);
export const useEditAccount = () => useContext(EditAccount);

/**
 * Opening the new-account dialog: the same one the side panel's add control opens (null until the budget list names the
 * budget, as the side panel's).
 */
export const AddAccount = createContext<(() => void) | null>(null);
export const useAddAccount = () => useContext(AddAccount);
