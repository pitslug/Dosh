import type { Api } from './api';
import { createHttpApi, signInUrl } from './http';
import { createFixtureApi } from './fixtures';
import { FIXTURE_TODAY } from './fixtures/seed';
import { reportBudgetGone } from './budgetGone';
import { reportBudgetViewOnly } from './budgetViewOnly';

/** VITE_USE_FIXTURES=true (or `npm run dev:fixtures`) runs against invented data instead of the API. */
export const useFixtures = import.meta.env.VITE_USE_FIXTURES === 'true';

/** The day the fixtures are fixed on (yyyy-MM-dd), or null against the real API. The clock reads it from here, so no other file imports the fixtures. */
export const fixtureToday: string | null = useFixtures ? FIXTURE_TODAY : null;

const toSignIn = () => window.location.assign(signInUrl(window.location));
const options = { onUnauthorised: toSignIn, onBudgetNotFound: reportBudgetGone, onBudgetViewOnly: reportBudgetViewOnly };

export const api: Api = useFixtures ? createFixtureApi(options) : createHttpApi(options);

export { ApiError, errorText, isBudgetNotFound, isUndoStepDead } from './api';
export type { Api, BudgetApi } from './api';
