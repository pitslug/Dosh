import { L } from '../../labels';
import { chooseFullSite, choosePhoneVersion, PHONE_PATH, type Site } from '../../phoneSite';
import { useAuthConfig } from '../../queries';
import { Seg } from '../../ui/Seg';
import { useToast } from '../../ui/Toast';

const SITES: readonly (readonly [Site, string])[] = [['phone', L.deviceApp], ['full', L.deviceWeb]];

/** A page load of its own: the phone version is not this client's. */
const openAddress = (path: string) => window.location.assign(path);

/**
 * This device (SPEC 4.44; owner, 22 December 2026): App or Web, for a browser whose screen was judged wrongly. For everyone, on
 * every screen, while the server holds the phone version. Web is the one pressed, because the website is what is open; App keeps
 * the choice and opens the phone version, and Web keeps this browser on the website. `leave` is for tests.
 */
export function DeviceSwitch({ leave = openAddress }: { leave?: (path: string) => void }) {
  const toast = useToast();
  if (useAuthConfig().data?.phoneVersion !== true) return null;
  const choose = (site: Site) => {
    try {
      (site === 'phone' ? choosePhoneVersion : chooseFullSite)(window.localStorage);
    } catch { /* storage switched off: nothing kept, and App still opens */ }
    if (site === 'phone') leave(PHONE_PATH);
    else toast(L.staysOnWeb); // Web was already the one pressed: the words are what says it was kept
  };
  return <div className="setdevice"><h2>{L.thisDevice}</h2><Seg label={L.thisDevice} options={SITES} value="full" onChange={choose} /></div>;
}
