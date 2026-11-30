import type { Api } from './api';
import { createHttpApi, signInUrl } from './http';
import { createFixtureApi } from './fixtures';
import { reportBudgetGone } from './budgetGone';

/** VITE_USE_FIXTURES=true (or `npm run dev:fixtures`) runs against invented data instead of the API. */
export const useFixtures = import.meta.env.VITE_USE_FIXTURES === 'true';

const toSignIn = () => window.location.assign(signInUrl(window.location));
const options = { onUnauthorised: toSignIn, onBudgetNotFound: reportBudgetGone };

export const api: Api = useFixtures ? createFixtureApi(options) : createHttpApi(options);

export { ApiError, errorText, isBudgetNotFound, isUndoStepDead } from './api';
export type { Api, BudgetApi } from './api';
