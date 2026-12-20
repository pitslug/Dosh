import app from '../app.json';

/** This app's version. The release build writes it into app.json (`version.mjs phone`); 0.0.0 is a development build. */
export const APP_VERSION: string = app.expo.version;
/** The oldest server the app works with: the last release whose contract.json gained something the app relies on (docs/SPEC.md 4.41). */
export const SERVER_NEEDED = '1.3.0';
export const RELEASES = 'https://github.com/pitslug/Dosh/releases/latest';
/** One release's page. Never the newest for a server that runs another: that app could need a newer server, and Android installs nothing older over it. */
export const releasePage = (version: string) => `https://github.com/pitslug/Dosh/releases/tag/v${version}`;

/** A release's three numbers, or null for anything else: a development or test build's number does not say what it holds. */
const release = (v: unknown) => {
  const m = typeof v === 'string' ? /^(\d{1,9})\.(\d{1,9})\.(\d{1,9})$/.exec(v) : null;
  return m && v !== '0.0.0' ? [Number(m[1]), Number(m[2]), Number(m[3])] as const : null;
};
/** Whether `a` is a release before the release `b`; false when either is not a release. */
export function older(a: unknown, b: unknown): boolean {
  const x = release(a), y = release(b);
  if (!x || !y) return false;
  const i = x.findIndex((n, at) => n !== y[at]);
  return i >= 0 && x[i]! < y[i]!;
}

/** Whether the app and the server can work together, judged on releases alone. */
export function judge(answer: { version?: unknown; oldestApp?: unknown }, mine = APP_VERSION, needed = SERVER_NEEDED): 'ok' | 'updateApp' | 'updateServer' {
  if (older(mine, answer.oldestApp)) return 'updateApp';
  return older(answer.version, needed) ? 'updateServer' : 'ok';
}
