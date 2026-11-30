import { useFixtures } from './api';
import { FIXTURE_TODAY } from './api/fixtures/seed';
import { parseIso } from './dates';

/** Today as a local calendar day. The fixtures are fixed on the day the mock-ups show. */
export function today(): Date {
  if (useFixtures) return parseIso(FIXTURE_TODAY);
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth(), now.getDate());
}

/** This moment, for formatting a server timestamp as "Today, 9:14 am". In fixtures, mid-morning on the fixtures' day. */
export function now(): Date {
  if (!useFixtures) return new Date();
  const d = parseIso(FIXTURE_TODAY);
  d.setHours(10, 30);
  return d;
}
