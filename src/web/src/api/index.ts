import type { Api } from './api';
import { createHttpApi, signInUrl } from './http';
import { createFixtureApi, HOUSEHOLD_ASSISTANT_MARKS } from './fixtures';
import { FIXTURE_TODAY } from './fixtures/seed';
import { reportBudgetGone } from './budgetGone';
import { reportBudgetViewOnly } from './budgetViewOnly';
import { readInstall } from '../shell/updateInstall';

/** VITE_USE_FIXTURES=true (or `npm run dev:fixtures`) runs against invented data instead of the API. */
export const useFixtures = import.meta.env.VITE_USE_FIXTURES === 'true';

/** The day the fixtures are fixed on (yyyy-MM-dd), or null against the real API. The clock reads it from here, so no other file imports the fixtures. */
export const fixtureToday: string | null = useFixtures ? FIXTURE_TODAY : null;

/**
 * Whether this page has asked for an update (SPEC 4.36). From then on it sends nothing, a read tried again included, and goes
 * nowhere: until the update is in, another program could be the one that answers.
 */
const stopped = () => readInstall().installing !== null;
export const fetchUntilInstalling: typeof fetch = (input, init) => stopped() ? new Promise(() => {}) : fetch(input, init);

const toSignIn = () => { if (!stopped()) window.location.assign(signInUrl(window.location)); };
const options = { onUnauthorised: toSignIn, onBudgetNotFound: reportBudgetGone, onBudgetViewOnly: reportBudgetViewOnly };

// The fixtures run as an app show what the AI assistant changed (SPEC 4.42); tests start with no marks.
export const api: Api = useFixtures ? createFixtureApi({ ...options, assistantMarks: HOUSEHOLD_ASSISTANT_MARKS }) : createHttpApi({ ...options, fetch: fetchUntilInstalling });

export { ApiError, asksForProof, errorText, isBudgetNotFound, isCodeRefused, isUndoStepDead } from './api';
export type { Api, BudgetApi } from './api';
