import { ApiError } from '../api';
import type { SecondFactorStart } from '../types';

/**
 * Two-step sign-in on the invented server (docs/SPEC.md 4.45). There is no real authenticator app here, so any six digits
 * are a right code but 000000, and each is right once, as on the server. The words, codes, statuses and order of checks are
 * the server's (src/Api/Auth/SecondFactorEndpoints.cs and FreshSignIn.cs; the words are pinned to them by the test).
 */
export const WORDS = {
  needed: 'Enter the code from your authenticator app. If this app has no box for it, update the app.',
  code: 'Enter the code from your authenticator app to make this change.',
  both: 'Enter your current password and the code from your authenticator app to make this change.',
  wrong: 'That code is not right. Codes change every 30 seconds and work once.',
  tries: 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.',
  triesCodeAlone: 'Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone may be using your account: sign out everywhere and change your password.',
  unreadable: 'Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.',
  setUpTries: 'Too many wrong codes. Wait a few minutes and try again.',
  on: 'Two-step sign-in is already on.',
  off: 'Two-step sign-in is off.',
  unavailable: 'Two-step sign-in is for people who sign in with a password.',
  keysNotKept: 'Two-step sign-in cannot be turned on until the server keeps its signing keys. Set DATA_DIR to a kept volume first.',
  startAgain: 'That set-up has run out. Start again and scan the new picture.',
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
  ({ on: true, startedAt: 0, used: new Set(), backup: [], unreadable: false, ...over, wrong: over.wrong ?? { signIn: 0, fresh: 0, confirm: 0 } });

export function fixtureSecondFactors(seed: Record<string, FixtureTwoStep>) {
  const all = new Map(Object.entries(seed).map(([id, s]) => {
    const given = s.backupCodes ?? [];
    return [id, factor({ backup: [...given, ...newCodes(Math.max(0, s.left - given.length))].map(plain), unreadable: s.unreadable ?? false })];
  }));
  const preview = factor({ backup: [plain(FIXTURE_BACKUP_CODE)] });

  /** Spends a right code; otherwise throws the refusal, with what a fresh sign-in would also ask for. */
  function spend(f: Factor, typed: string, purpose: Purpose, status: 400 | 401 | 403, need: 'code' | 'password_and_code' | null = null): void {
    const refuse = (words: string, code: string, s: number = status) => { throw new ApiError(s, words, need, code); };
    const kept = typed.replace(/[\s-]/g, ''), code = plain(typed);
    if (/^\d{6}$/.test(kept)) {
      if (f.wrong[purpose] >= MAX_WRONG) refuse(purpose === 'confirm' ? WORDS.setUpTries : need === 'code' ? WORDS.triesCodeAlone : WORDS.tries, 'second_factor_tries', 429);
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
      if (!code?.trim()) throw new ApiError(401, WORDS.needed, null, 'second_factor_needed');
      spend(f, code, 'signIn', 401);
    },
    /** The code part of a fresh sign-in, for someone who has it on. */
    fresh(id: string, code: string, need: 'code' | 'password_and_code'): void {
      const f = all.get(id);
      if (f) spend(f, code, 'fresh', 403, need);
    },
    start(id: string, app: string, username: string): SecondFactorStart {
      const secret = random('ABCDEFGHIJKLMNOPQRSTUVWXYZ234567', 32), e = encodeURIComponent;
      // Wrong codes are counted for the person, so starting again gives no more tries.
      all.set(id, factor({ on: false, startedAt: Date.now(), wrong: all.get(id)?.wrong }));
      return { secret, uri: `otpauth://totp/${e(app)}:${e(username)}?secret=${secret}&issuer=${e(app)}&algorithm=SHA1&digits=6&period=30` };
    },
    confirm(id: string, code: string): string[] {
      const f = all.get(id);
      if (f?.on) throw new ApiError(409, WORDS.on, null, 'second_factor_on');
      if (!f || Date.now() - f.startedAt > START_FOR_MS) throw new ApiError(409, WORDS.startAgain, null, 'second_factor_start_again');
      spend(f, code, 'confirm', 400);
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
