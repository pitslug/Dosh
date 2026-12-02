import { fixtureToday } from './api';
import { parseIso } from './dates';

/** Today as a local calendar day. The fixtures are fixed on the day the mock-ups show. */
export function today(): Date {
  if (fixtureToday) return parseIso(fixtureToday);
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth(), now.getDate());
}

/** This moment, for formatting a server timestamp as "Today, 9:14 am". In fixtures, mid-morning on the fixtures' day. */
export function now(): Date {
  if (!fixtureToday) return new Date();
  const d = parseIso(fixtureToday);
  d.setHours(10, 30);
  return d;
}
