import { parseIso, shortDate, toIso } from '../../dates';

/**
 * The account header's "Last reconciled ...": today, a day in today's year as "30 Nov", and a day in any other year with
 * its year, "30 Nov 2025" (owner, 4 December 2026).
 */
export function lastReconciledText(at: string | null, today: Date): string {
  if (!at) return 'Not reconciled yet';
  let day: string;
  if (/^\d{4}-\d{2}-\d{2}$/.test(at)) {
    // A plain date is that day wherever this runs (new Date would read it as UTC midnight, the day before west of
    // Greenwich). One that is not a real day (30 February) is shown as given, never rolled into the next month.
    if (toIso(parseIso(at)) !== at) return `Last reconciled ${at}`;
    day = at;
  } else {
    // A timestamp, often in UTC: the local calendar day is the one to show.
    const parsed = new Date(at);
    day = Number.isNaN(parsed.getTime()) ? at.slice(0, 10) : toIso(parsed);
  }
  if (day === toIso(today)) return 'Last reconciled today';
  const date = parseIso(day);
  const sameYear = date.getFullYear() === today.getFullYear();
  return `Last reconciled ${shortDate(date)}${sameYear ? '' : ` ${date.getFullYear()}`}`;
}
