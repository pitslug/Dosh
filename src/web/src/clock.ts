import { useFixtures } from './api';
import { FIXTURE_TODAY } from './api/fixtures/seed';
import { parseIso } from './dates';

/** Today as a local calendar day. The fixtures are fixed on the day the mock-ups show. */
export function today(): Date {
  if (useFixtures) return parseIso(FIXTURE_TODAY);
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth(), now.getDate());
}
