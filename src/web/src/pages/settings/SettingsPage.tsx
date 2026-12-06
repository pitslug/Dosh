import { useCallback, useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { SettingsViewerPreview } from '../../dev/preview';
import { signInErrorText } from '../../labels';
import { useMe } from '../../queries';
import { sectionOf, type SettingsSection } from '../../settings/logic';
import { BankFeedSection } from './BankFeedSection';
import { BudgetSection } from './BudgetSection';
import { PeopleSection } from './PeopleSection';
import type { SectionProps } from './SectionHead';
import { SsoSection } from './SsoSection';

const SECTIONS: readonly (readonly [SettingsSection, string, string])[] = [
  ['people', 'People', 'Who can sign in'], ['sso', 'Single sign-on', 'Sign in through a provider'], ['budget', 'Budgets', 'Create and delete budgets'],
  ['bankfeed', 'Bank feed', 'Connect accounts through openfeed'],
];

/**
 * Settings (SPEC 4.1b): the app's settings. People (a member's "Your account") and, for an administrator, Single sign-on,
 * Budgets and Bank feed, chosen by `?section=`. A budget's own settings are on its Budget settings page, not here.
 * A single-sign-on round trip comes back to `/settings?section=...` with `error=<code>` if it was refused
 * and `step=` when the single sign-on steps started it; both are read once and taken out of the address.
 */
export function SettingsPage() {
  const me = useMe().data;
  const [params, setParams] = useSearchParams();
  const [notice, setNotice] = useState(() => signInErrorText(params.get('error')));
  // What the round trip brought back is used once: spent by the section that used it, or by moving to another section.
  const [returned, setReturned] = useState(() => ({ step: params.get('step'), error: params.has('error') }));
  const spend = useCallback(() => setReturned({ step: null, error: false }), []);
  const titleRef = useRef<HTMLHeadingElement>(null);
  const moved = useRef(false);
  const section = sectionOf(params.get('section'), me?.isAdmin ?? false);

  useEffect(() => {
    if (!params.has('error') && !params.has('step')) return;
    const rest = new URLSearchParams(params);
    rest.delete('error');
    rest.delete('step');
    setParams(rest, { replace: true });
  }, [params, setParams]);

  useEffect(() => {
    if (moved.current) titleRef.current?.focus();
    moved.current = false;
  }, [section]);

  if (!me) return null;

  function go(s: SettingsSection) {
    moved.current = true;
    setNotice('');
    spend();
    setParams({ section: s });
  }

  const list = SECTIONS.filter(([s]) => s === 'people' || me.isAdmin);
  const props: SectionProps = { me, titleRef, notice, go };
  return (
    <>
      <aside className="pane">
        <nav className="setnav" aria-label="Settings sections">
          <h2>Settings</h2>
          {list.map(([s, title, sub]) => {
            const own = s === 'people' && !me.isAdmin;
            return (
              <button key={s} type="button" aria-current={s === section ? 'page' : undefined} onClick={() => go(s)}>
                <span>{own ? 'Your account' : title}</span><small>{own ? 'How you sign in' : sub}</small>
              </button>
            );
          })}
        </nav>
        <SettingsViewerPreview />
      </aside>
      <div className={'pane setpane' + (section === 'people' ? ' fill' : '')}>
        {section === 'budget' && me.isAdmin && <BudgetSection {...props} />}
        {section === 'people' && <PeopleSection {...props} />}
        {section === 'bankfeed' && me.isAdmin && <BankFeedSection {...props} />}
        {section === 'sso' && <SsoSection {...props} returned={returned} onSpent={spend} />}
      </div>
    </>
  );
}
