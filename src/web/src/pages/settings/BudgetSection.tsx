import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../../api';
import type { Weekday } from '../../api/types';
import { today } from '../../clock';
import { monthTitle, toIsoMonth, WEEKDAY_NAME, WEEKDAYS } from '../../dates';
import { keys, useBudget, useSettings } from '../../queries';
import { useToast } from '../../ui/Toast';
import { SectionHead, type SectionProps } from './SectionHead';

/** Budget: the household's own settings. For now, the weekday weeks are counted by. */
export function BudgetSection({ titleRef, notice }: SectionProps) {
  const { data, error } = useSettings();
  // How many weeks this month has under the setting is the server's figure, not worked out here.
  const month = toIsoMonth(today());
  const { data: budget } = useBudget(month, 'month', 'now');
  const qc = useQueryClient();
  const toast = useToast();
  const [problem, setProblem] = useState('');

  async function change(weekCountWeekday: Weekday) {
    setProblem('');
    try {
      await api.updateSettings({ weekCountWeekday });
      await Promise.all([qc.invalidateQueries({ queryKey: keys.settings }), qc.invalidateQueries({ queryKey: keys.budgetAll })]);
      toast(`Weeks are now counted by ${WEEKDAY_NAME[weekCountWeekday]}s`);
    } catch (e) {
      setProblem(errorText(e));
    }
  }

  return (
    <section aria-labelledby="sec-title">
      <SectionHead title="Budget" intro="How this household’s budget works things out. These apply to everyone who uses it." titleRef={titleRef} notice={notice} />
      <div className="setting">
        <div>
          <h2><label htmlFor="set-weekday">Weekday used to count weeks</label></h2>
          <p className="note">
            A weekly amount needs one week of money for each time this weekday falls in the month, so some months need 4 weeks and some 5.
            Pick the day most of your weekly spending is counted from, usually payday.
          </p>
        </div>
        <div className="field sm">
          <select id="set-weekday" value={data?.weekCountWeekday ?? ''} disabled={!data} onChange={(e) => void change(e.target.value as Weekday)}>
            {!data && <option value="">Loading</option>}
            {WEEKDAYS.map((w) => <option key={w} value={w}>{WEEKDAY_NAME[w]}</option>)}
          </select>
          {budget && budget.weekCountWeekday === data?.weekCountWeekday && <small>{monthTitle(month)} has {budget.weeksInMonth} of them.</small>}
        </div>
      </div>
      {(problem || error) && <p className="err" role="alert">{problem || error?.message}</p>}
      <div className="setting later">More budget settings will join this list as they are added, each with its explanation on the left and its control on the right.</div>
    </section>
  );
}
