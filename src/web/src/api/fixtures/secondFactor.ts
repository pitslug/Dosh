import { ApiError } from '../api';
import type { SecondFactorStart } from '../types';

/**
 * Two-step sign-in on the invented server (docs/SPEC.md 4.45). There is no real authenticator app here, so any six digits
 * are a right code but 000000, and each is right once, as on the server. The words and codes are the server's.
 */
export const WORDS = {
  needed: 'Enter the code from your authenticator app. If this app has no box for it, update the app.',
  code: 'Enter the code from your authenticator app to make this change.',
  both: 'Enter your current password and the code from your authenticator app to make this change.',
  wrong: 'That code is not right. Codes change every 30 seconds and work once.',
  tries: 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.',
  unreadable: 'Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.',
  on: 'Two-step sign-in is already on.',
  unavailable: 'Two-step sign-in needs password sign-in turned on, and a password.',
  keysNotKept: 'Two-step sign-in cannot be turned on while the signing keys are not being kept in the data folder.',
  startAgain: 'That took too long, so the setup key no longer works. Start again.',
  notYours: 'Turn yours off in your own settings.',
} as const;

/** The one backup code the sign-in page's preview takes ("Two-step sign-in" under the card). */
export const FIXTURE_BACKUP_CODE = 'fxtr-bkup-c0de-0000';

export interface FixtureTwoStep { left: number; backupCodes?: string[]; unreadable?: boolean }
type Purpose = 'signIn' | 'fresh' | 'confirm';
interface Factor { on: boolean; startedAt: number; used: Set<string>; backup: string[]; unreadable: boolean; wrong: Record<Purpose, number> }

const ALPHABET = '0123456789abcdefghjkmnpqrstvwxyz';
const START_FOR_MS = 15 * 60_000;
const MAX_WRONG = 5;
const plain = (code: string) => code.toLowerCase().replace(/[\s-]/g, '').replace(/o/g, '0').replace(/[il]/g, '1');
const random = (from: string, length: number) => Array.from(crypto.getRandomValues(new Uint8Array(length)), (b) => from[b % from.length]).join('');
const newCodes = (n: number) => Array.from({ length: n }, () => random(ALPHABET, 16).replace(/(.{4})(?=.)/g, '$1-'));
const factor = (over: Partial<Factor>): Factor =>
  ({ on: true, startedAt: 0, used: new Set(), backup: [], unreadable: false, wrong: { signIn: 0, fresh: 0, confirm: 0 }, ...over });

export function fixtureSecondFactors(seed: Record<string, FixtureTwoStep>) {
  const all = new Map(Object.entries(seed).map(([id, s]) => {
    const given = s.backupCodes ?? [];
    return [id, factor({ backup: [...given, ...newCodes(Math.max(0, s.left - given.length))].map(plain), unreadable: s.unreadable ?? false })];
  }));
  const preview = factor({ backup: [plain(FIXTURE_BACKUP_CODE)] });

  /** Spends a right code; otherwise throws the refusal, with what a fresh sign-in would also ask for. */
  function spend(f: Factor, typed: string, purpose: Purpose, status: 401 | 403, need: 'code' | 'password_and_code' | null = null): void {
    const refuse = (words: string, code: string, s: number = status) => { throw new ApiError(s, words, s === 403 ? need : null, code); };
    const code = plain(typed);
    if (/^\d{6}$/.test(code)) {
      if (f.wrong[purpose] >= MAX_WRONG) refuse(WORDS.tries, 'second_factor_tries', 429);
      if (f.unreadable) refuse(WORDS.unreadable, 'second_factor_unreadable');
      if (code === '000000' || f.used.has(code)) { f.wrong[purpose]++; refuse(WORDS.wrong, 'second_factor_wrong'); }
      f.used.add(code);
      f.wrong[purpose] = 0;
      return;
    }
    if (!f.backup.includes(code)) refuse(WORDS.wrong, 'second_factor_wrong');
    f.backup = f.backup.filter((b) => b !== code);
  }

  const isOn = (id: string) => all.get(id)?.on ?? false;
  return {
    isOn,
    left: (id: string) => (isOn(id) ? all.get(id)?.backup.length ?? 0 : 0),
    /** The code part of a sign-in whose password was right; `ask`: the preview, which asks everyone. */
    signIn(id: string, code: string | undefined, ask: boolean): void {
      const f = isOn(id) ? all.get(id) : ask ? preview : undefined;
      if (!f) return;
      if (!code) throw new ApiError(401, WORDS.needed, null, 'second_factor_needed');
      spend(f, code, 'signIn', 401);
    },
    /** The code part of a fresh sign-in, for someone who has it on. */
    fresh(id: string, code: string, need: 'code' | 'password_and_code'): void {
      const f = all.get(id);
      if (f) spend(f, code, 'fresh', 403, need);
    },
    start(id: string, app: string, username: string): SecondFactorStart {
      const secret = random('ABCDEFGHIJKLMNOPQRSTUVWXYZ234567', 32), e = encodeURIComponent;
      all.set(id, factor({ on: false, startedAt: Date.now() }));
      return { secret, uri: `otpauth://totp/${e(app)}:${e(username)}?secret=${secret}&issuer=${e(app)}&algorithm=SHA1&digits=6&period=30` };
    },
    confirm(id: string, code: string): string[] {
      const f = all.get(id);
      if (f?.on) throw new ApiError(409, WORDS.on, null, 'second_factor_on');
      if (!f || Date.now() - f.startedAt > START_FOR_MS) throw new ApiError(409, WORDS.startAgain, null, 'second_factor_start_again');
      spend(f, code, 'confirm', 403);
      f.on = true;
      return this.renew(id);
    },
    renew(id: string): string[] {
      const f = all.get(id), codes = newCodes(10);
      if (f) f.backup = codes.map(plain);
      return codes;
    },
    off(id: string): void { all.delete(id); },
  };
}
