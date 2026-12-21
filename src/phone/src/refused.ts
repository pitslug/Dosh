import { ApiError } from '../../web/src/api/api';

/** What the app says when its server gives no answer at all, wherever it is asked. */
export const CANT_REACH = "Can't reach your server.";

/**
 * Whether the server itself said no, so nothing was saved. No answer at all is not a no; nor is an error page from whatever
 * stands in front of the server (a reverse proxy's 502, 504 and the like carry no problem body of ours): the change it was
 * passing on may have been saved.
 */
export const wasRefused = (e: unknown): e is ApiError => e instanceof ApiError && !(e.status >= 502 && e.problem === null);
