// Preview switches for fixtures mode only. Nothing outside src/api/index.ts imports
// the fixtures module statically: these switches are loaded with a dynamic import
// behind the build-time constant in ./preview, so a production build drops them.
import { useState } from 'react';
import {
  BANK_FEED_STATES, getBankFeedState, setBankFeedState,
  FIXTURE_EXPIRED_INVITE_TOKEN, FIXTURE_INVITE_TOKEN, FIXTURE_VIEWERS, getSignInCase, getSignInSetup, getViewer, setSignInCase, setSignInSetup, setViewer,
  SIGN_IN_CASES, SIGN_IN_SETUPS,
} from '../api/fixtures';

/** On the sign-in page: which sign-in set-up the invented server has (password, single sign-on, first run). */
export function SignInCaseSwitch({ onChange }: { onChange: () => void }) {
  const [current, setCurrent] = useState(getSignInCase);
  return (
    <div className="switch" role="group" aria-label="Which set-up to preview">
      {SIGN_IN_CASES.map(([c, text]) => (
        <button key={c} type="button" aria-pressed={c === current} onClick={() => { setSignInCase(c); setCurrent(c); onChange(); }}>{text}</button>
      ))}
    </div>
  );
}

/** In Settings, Single sign-on: whether the invented server's sign-in is set up in the app or fixed by its environment. */
export function SignInSetupSwitch({ onChange }: { onChange: () => void }) {
  const [current, setCurrent] = useState(getSignInSetup);
  return (
    <div className="seg" role="group" aria-label="Which set-up to preview">
      {SIGN_IN_SETUPS.map(([v, text]) => (
        <button key={v} type="button" aria-pressed={v === current} onClick={() => { setSignInSetup(v); setCurrent(v); onChange(); }}>{text}</button>
      ))}
    </div>
  );
}

/** In Settings, Bank feed: where the invented server's bank feed starts, as the mock-up's states. Switching reloads. */
export function BankFeedStateSwitch() {
  const current = getBankFeedState();
  return (
    <div className="seg" role="group" aria-label="Bank feed state to preview (fixtures only)">
      {BANK_FEED_STATES.map(([v, text]) => (
        <button key={v} type="button" aria-pressed={v === current} onClick={() => { setBankFeedState(v); window.location.reload(); }}>{text}</button>
      ))}
    </div>
  );
}

/** In Settings: who the invented server signs you in as, and invite links to try while signed out. Switching reloads. */
export function SettingsViewerSwitch() {
  const current = getViewer();
  return (
    <div className="setnav" style={{ paddingTop: 0 }}>
      <div className="seg" role="group" aria-label="Who to preview as (fixtures only)">
        {FIXTURE_VIEWERS.map(([v, text]) => (
          <button key={v} type="button" aria-pressed={v === current} onClick={() => { setViewer(v); window.location.reload(); }}>{text}</button>
        ))}
      </div>
      <small>Fixtures only. Sign out, then open <a href={`/join#${FIXTURE_INVITE_TOKEN}`}>an invite link</a> or <a href={`/join#${FIXTURE_EXPIRED_INVITE_TOKEN}`}>an expired one</a>.</small>
    </div>
  );
}
