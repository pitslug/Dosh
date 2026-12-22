import { useEffect, useState, type ReactNode } from 'react';
import { useFixtures } from '../api';
import { chosenSite, PHONE_PATH, PHONE_SCREEN_QUERY, shouldMoveToPhone, type PhoneMoveFacts } from '../phoneSite';
import { useAuthConfig } from '../queries';

/** Replaces the address, so Back does not return to the bare address. */
const replaceAddress = (path: string) => window.location.replace(path);

/** What the browser says as the page loads. Storage the browser will not open reads as no choice. */
function factsAtLoad(): Omit<PhoneMoveFacts, 'needsSetup' | 'phoneVersion'> {
  const { pathname, search, hash } = window.location;
  let chosen: PhoneMoveFacts['chosen'] = null;
  try { chosen = chosenSite(window.localStorage); } catch { /* no storage: no choice */ }
  return {
    address: pathname + search + hash,
    phoneScreen: typeof window.matchMedia === 'function' && window.matchMedia(PHONE_SCREEN_QUERY).matches,
    chosen,
  };
}

/**
 * The one move from the website to the phone version (SPEC 4.44, "Getting phones there"). It sits above the router, so it
 * reads the address the page loaded before anything sends it elsewhere, and judges once: a phone that loaded exactly `/`
 * with no choice made, or any browser that chose the phone version, waits for `/auth/config` (drawing nothing of the website meanwhile) and, unless the server
 * waits for its first account or holds no phone version, replaces the address with `/phone/`. Every other load draws the website at once and is
 * never moved later. Never on the fixtures: the dev server has no `/phone/`. `leave` is for tests.
 */
export function PhoneMove({ children, leave = replaceAddress }: { children: ReactNode; leave?: (path: string) => void }) {
  const [facts] = useState(() => (useFixtures ? null : factsAtLoad()));
  const { data: config, isPending } = useAuthConfig();
  // Decided once, from the first answer: a later read of the config (after the first account is made) moves nothing.
  const [decision, setDecision] = useState<'wait' | 'stay' | 'move'>(
    () => (facts && shouldMoveToPhone({ ...facts, needsSetup: false, phoneVersion: true }) ? 'wait' : 'stay'));

  useEffect(() => {
    if (decision !== 'wait' || !facts) return;
    if (config) {
      const move = shouldMoveToPhone({ ...facts, needsSetup: config.needsSetup, phoneVersion: config.phoneVersion === true });
      setDecision(move ? 'move' : 'stay');
      if (move) leave(PHONE_PATH);
    } else if (!isPending) {
      setDecision('stay'); // The server could not be read: the website says so itself.
    }
  }, [decision, facts, config, isPending, leave]);

  return decision === 'stay' ? <>{children}</> : null;
}
