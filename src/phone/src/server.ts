/** The server's address as a person types it, read into the one form the app keeps: `https://host[:port][/path]`. */
export type ServerAddress = { ok: true; url: string } | { ok: false; why: string };

const SHAPE = /^(?:(https?):\/\/)?([a-z0-9](?:[a-z0-9.-]*[a-z0-9])?)(?::(\d{1,5}))?((?:\/[A-Za-z0-9._~-]+)*)\/*$/i;

/**
 * HTTPS only (docs/SPEC.md 4.41): a password and a session would cross the network readable. `allowHttp` is true only in a
 * development build, for a server on the machine it is built on.
 */
export function readServerAddress(text: string, allowHttp: boolean): ServerAddress {
  const m = SHAPE.exec(text.trim());
  if (!m || !m[2]) return { ok: false, why: 'Enter the address you open in your browser, such as dosh.example.net.' };
  const scheme = (m[1] ?? 'https').toLowerCase();
  if (scheme === 'http' && !allowHttp) return { ok: false, why: 'The app only connects over HTTPS.' };
  if (m[3] && (Number(m[3]) < 1 || Number(m[3]) > 65535)) return { ok: false, why: 'Check the number after the colon.' };
  return { ok: true, url: `${scheme}://${m[2].toLowerCase()}${m[3] ? `:${m[3]}` : ''}${m[4] ?? ''}` };
}
