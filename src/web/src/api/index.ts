import type { Api } from './api';
import { createHttpApi, signInUrl } from './http';
import { createFixtureApi } from './fixtures';

/** VITE_USE_FIXTURES=true (or `npm run dev:fixtures`) runs against invented data instead of the API. */
export const useFixtures = import.meta.env.VITE_USE_FIXTURES === 'true';

const toSignIn = () => window.location.assign(signInUrl(window.location));

export const api: Api = useFixtures ? createFixtureApi({ onUnauthorised: toSignIn }) : createHttpApi({ onUnauthorised: toSignIn });

export { ApiError, errorText } from './api';
export type { Api } from './api';
