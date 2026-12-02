// The day the fixtures and the mock-ups are fixed on. Its own module, so the client's clock can read it without pulling
// the invented seed data into a production build (a module's top-level calls are kept even when nothing uses them).

/** Thursday 10 December 2026, the day the mock-ups show. */
export const FIXTURE_TODAY = '2026-12-10';
export const FIXTURE_MONTH = '2026-12';
