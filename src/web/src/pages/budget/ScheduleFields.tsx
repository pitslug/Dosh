import { useEffect, useState, type ReactNode } from 'react';
import { api, ApiError } from '../../api';
import type { Id, IsoDate, Weekday, WeekendRule, WeekOfMonth } from '../../api/types';
import { NTH_CHOICES, PATTERN_CHOICES, scheduleFromForm, WEEKEND_CHOICES, type PatternChoice, type ScheduleForm } from '../../budget/schedule';
import { dayText, WEEKDAY_NAME, WEEKDAYS } from '../../dates';

export function Field({ id, label, children }: { id: string; label: string; children: ReactNode }) {
  return <div className="field sm"><label htmlFor={id}>{label}</label>{children}</div>;
}

type Preview = { dates: IsoDate[] } | { error: string } | { unavailable: true } | null;

/** The next four dates, from the server. Never worked out in the browser. */
function useSchedulePreview(budgetId: Id, form: ScheduleForm): Preview {
  const [preview, setPreview] = useState<Preview>(null);
  const built = scheduleFromForm(form);
  const key = JSON.stringify(built) + form.startDate;
  useEffect(() => {
    if ('error' in built) { setPreview({ error: built.error }); return; }
    let live = true;
    const timer = window.setTimeout(() => {
      api.forBudget(budgetId).previewSchedule({ startDate: form.startDate, schedule: built.schedule, count: 4 })
        .then((r) => { if (live) setPreview({ dates: r.dates }); })
        .catch((e: unknown) => {
          if (!live) return;
          if (e instanceof ApiError && (e.status === 404 || e.status === 405)) setPreview({ unavailable: true });
          else setPreview({ error: e instanceof ApiError ? e.message : 'Could not reach the server to check the dates.' });
        });
    }, 350);
    return () => { live = false; window.clearTimeout(timer); };
    // The key covers every input that changes the request.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);
  return preview;
}

/**
 * "How often" for a need by a date or a pay: the patterns of SPEC 2.1 in plain words, with a live preview of the next
 * dates. A pay is offered every pattern. A need by a date is not offered every N weeks (owner, 2 December 2026: weekly and
 * fortnightly rhythms are the amount kinds), unless it is stored that way: offerWeeks says which, and patternNote is
 * the line under the chooser.
 */
export function ScheduleFields({ budgetId, idPrefix, form, onChange, startLabel = 'First date that counts', nextDue, offerWeeks = true, patternNote }: {
  budgetId: Id; idPrefix: string; form: ScheduleForm; onChange: (f: ScheduleForm) => void; startLabel?: string; nextDue?: IsoDate | null;
  offerWeeks?: boolean; patternNote?: string;
}) {
  const set = <K extends keyof ScheduleForm>(k: K, v: ScheduleForm[K]) => onChange({ ...form, [k]: v });
  const id = (s: string) => `${idPrefix}-${s}`;
  const preview = useSchedulePreview(budgetId, form);
  const months = (
    <Field id={id('months')} label="Every how many months">
      <input id={id('months')} inputMode="numeric" value={form.everyMonths} onChange={(e) => set('everyMonths', e.target.value)} />
    </Field>
  );

  return (
    <>
      <div className="two">
        <Field id={id('start')} label={startLabel}>
          <input id={id('start')} type="date" min="1900-01-01" max="2999-12-31" value={form.startDate} onChange={(e) => set('startDate', e.target.value)} />
        </Field>
        <Field id={id('pattern')} label="How often">
          <select id={id('pattern')} value={form.choice} onChange={(e) => set('choice', e.target.value as PatternChoice)}>
            {PATTERN_CHOICES.filter(([v]) => offerWeeks || v !== 'weeks').map(([v, text]) => <option key={v} value={v}>{text}</option>)}
          </select>
        </Field>
      </div>
      {patternNote && <p className="note">{patternNote}</p>}
      {form.choice === 'weeks' && (
        <div className="two">
          <Field id={id('weeks')} label="Every how many weeks">
            <input id={id('weeks')} inputMode="numeric" value={form.everyWeeks} onChange={(e) => set('everyWeeks', e.target.value)} />
          </Field>
          <p className="note">Counted from the first date.</p>
        </div>
      )}
      {form.choice === 'monthDay' && (
        <div className="two">
          <Field id={id('day')} label="Day of the month">
            <input id={id('day')} inputMode="numeric" value={form.day} onChange={(e) => set('day', e.target.value)} />
          </Field>
          {months}
        </div>
      )}
      {form.choice === 'lastDay' && <div className="two">{months}</div>}
      {form.choice === 'nthWeekday' && (
        <>
          <div className="two">
            <Field id={id('nth')} label="Which one">
              <select id={id('nth')} value={form.nth} onChange={(e) => set('nth', e.target.value as WeekOfMonth)}>
                {NTH_CHOICES.map(([v, text]) => <option key={v} value={v}>The {text}</option>)}
              </select>
            </Field>
            <Field id={id('weekday')} label="Weekday">
              <select id={id('weekday')} value={form.weekday} onChange={(e) => set('weekday', e.target.value as Weekday)}>
                {WEEKDAYS.map((w) => <option key={w} value={w}>{WEEKDAY_NAME[w]}</option>)}
              </select>
            </Field>
          </div>
          <div className="two">{months}</div>
        </>
      )}
      {form.choice === 'twice' && (
        <div className="two">
          <Field id={id('day')} label="First day">
            <input id={id('day')} inputMode="numeric" value={form.day} onChange={(e) => set('day', e.target.value)} />
          </Field>
          <Field id={id('day2')} label="Second day">
            <input id={id('day2')} inputMode="numeric" value={form.secondDay} onChange={(e) => set('secondDay', e.target.value)} />
          </Field>
        </div>
      )}
      <div className="two">
        <Field id={id('offset')} label="Days after (optional)">
          <input id={id('offset')} inputMode="numeric" value={form.offsetDays} onChange={(e) => set('offsetDays', e.target.value)} />
        </Field>
        <Field id={id('weekend')} label="If it lands on a weekend">
          <select id={id('weekend')} value={form.weekendRule} onChange={(e) => set('weekendRule', e.target.value as WeekendRule)}>
            {WEEKEND_CHOICES.map(([v, text]) => <option key={v} value={v}>{text}</option>)}
          </select>
        </Field>
      </div>
      <div className="preview" aria-live="polite">
        {preview === null && <small>Checking the dates…</small>}
        {preview && 'dates' in preview && (
          <><small>Next dates</small><span>{preview.dates.length ? preview.dates.map((d) => dayText(d)).join(' · ') : 'None after the first date'}</span></>
        )}
        {preview && 'error' in preview && <span className="neg" role="alert">{preview.error}</span>}
        {preview && 'unavailable' in preview && (
          <small>This server cannot show the dates before saving yet.{nextDue ? ` Saved next date: ${dayText(nextDue)}.` : ' The next date shows once saved.'}</small>
        )}
      </div>
    </>
  );
}
