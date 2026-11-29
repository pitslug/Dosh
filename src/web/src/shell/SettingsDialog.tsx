import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Me, Weekday } from '../api/types';
import { WEEKDAY_NAME, WEEKDAYS } from '../dates';
import { L } from '../labels';
import { keys, useSettings } from '../queries';
import { Dialog } from '../ui/Dialog';
import { useToast } from '../ui/Toast';
import { MySignIn } from './MySignIn';
import { People } from './People';
import { SignInPanel } from './SignInPanel';

function WeekdaySetting() {
  const { data, error } = useSettings();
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
    <>
      <div className="field sm">
        <label htmlFor="set-weekday">Weekday used to count weeks</label>
        <select id="set-weekday" value={data?.weekCountWeekday ?? ''} disabled={!data} onChange={(e) => void change(e.target.value as Weekday)}>
          {!data && <option value="">Loading</option>}
          {WEEKDAYS.map((w) => <option key={w} value={w}>{WEEKDAY_NAME[w]}</option>)}
        </select>
      </div>
      <p className="note">A weekly amount needs one week of money for each time this weekday falls in the month, so some months need 4 weeks and some 5.</p>
      {(problem || error) && <p className="err" role="alert">{problem || error?.message}</p>}
    </>
  );
}

export type SettingsTab = 'budget' | 'me' | 'people' | 'signin';
const TABS: readonly (readonly [SettingsTab, string, boolean])[] = [
  ['budget', 'This budget', false], ['me', 'My sign-in', false], ['people', 'People', true], ['signin', 'Signing in', true],
];

/**
 * Settings, in sections: the budget's own settings and the user's own sign-in
 * for everyone; the people who can sign in and how they sign in for an
 * administrator. `notice` is a message brought back from a single-sign-on round trip.
 */
export function SettingsDialog({ me, onClose, initialTab = 'budget', notice = '' }: { me: Me; onClose: () => void; initialTab?: SettingsTab; notice?: string }) {
  const tabs = TABS.filter(([, , adminOnly]) => !adminOnly || me.isAdmin);
  const [tab, setTab] = useState<SettingsTab>(tabs.some(([t]) => t === initialTab) ? initialTab : 'budget');
  return (
    <Dialog label={L.settings} onClose={onClose} wide>
      <h2>{L.settings}</h2>
      <div className="tabs" role="tablist" aria-label="Settings sections">
        {tabs.map(([t, text]) => (
          <button key={t} type="button" role="tab" id={`tab-${t}`} aria-selected={t === tab} aria-controls={`panel-${t}`} onClick={() => setTab(t)}>{text}</button>
        ))}
      </div>
      {notice && <p className="err" role="alert">{notice}</p>}
      <div className="tabpanel" role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
        {tab === 'budget' && <WeekdaySetting />}
        {tab === 'me' && <MySignIn me={me} />}
        {tab === 'people' && me.isAdmin && (
          <>
            <p className="note">
              To add someone who will sign in with single sign-on, give them a temporary password here. They sign in with it, then choose
              Connect single sign-on under My sign-in themselves.
            </p>
            <People me={me} />
          </>
        )}
        {tab === 'signin' && me.isAdmin && <SignInPanel />}
      </div>
      <div className="btnrow"><button type="button" className="btn ghost" onClick={onClose}>Close</button></div>
    </Dialog>
  );
}
