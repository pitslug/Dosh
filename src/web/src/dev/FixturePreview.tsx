// Preview switches for fixtures mode only. Nothing outside src/api/index.ts imports
// the fixtures module statically: these switches are loaded with a dynamic import
// behind the build-time constant in ./preview, so a production build drops them.
import { useState } from 'react';
import { getSignInCase, getSignInSetup, setSignInCase, setSignInSetup, SIGN_IN_CASES, SIGN_IN_SETUPS } from '../api/fixtures';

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

/** In Settings, Signing in: whether the invented server's sign-in is set up in the app or fixed by its environment. */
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
