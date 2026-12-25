/**
 * The fixtures' copy of the server's rule for a password anyone would try first (src/Api/Auth/ObviousPasswords.cs,
 * docs/SPEC.md 4.1): the same words and the same answers, both held to obviousPasswords.cases.json. Change the two together.
 */
const TOO_EASY = 'This password is too easy to guess: ';
export const OBVIOUS = {
  name: `${TOO_EASY}it is little more than the username or name.`,
  repeat: `${TOO_EASY}it repeats one or two characters.`,
  run: `${TOO_EASY}it runs along the keyboard, the alphabet or the numbers.`,
  word: `${TOO_EASY}it is a well-known word with little added.`,
};

const SHORTEST_NAME = 3;
const LETTERS_BESIDE_A_NAME = 4;
const LETTERS_BESIDE_A_WORD = 1;
const MOST_ADDED = 8;
const SHORTEST_RUN = 3;
const CHARACTERS_BESIDE_RUNS = 2;
const MOST_KNOWN_WORDS = 2;

// The two tables are made when asked for: a production build keeps calls made at module level, and would ship them.
const runs = () => [
  'abcdefghijklmnopqrstuvwxyz', '01234567890', 'qwertyuiop', 'asdfghjkl', 'zxcvbnm',
  '1qaz', '2wsx', '3edc', '4rfv', '5tgb', '6yhn', '7ujm', '1q2w3e4r5t6y7u8i9o0p',
  'q1w2e3r4t5y6u7i8o9p0', '147', '258', '369', '11223344556677889900',
].flatMap((r) => [r, [...r].reverse().join('')]);

const byLength = (a: string, b: string) => b.length - a.length;

const words = () => (
  'password passcode passphrase pass qwerty qwertz azerty letmein welcome changeme default '
  + 'admin administrator login master secret private guest user test testing temp temporary '
  + 'iloveyou sunshine princess dragon monkey football cricket baseball superman batman starwars '
  + 'shadow hello whatever trustno computer internet money budget banking finance australia sydney '
  + 'melbourne brisbane summer autumn winter spring monday tuesday wednesday thursday friday '
  + 'saturday sunday january february march april june july august september october november december'
).split(' ').sort(byLength);

const LOOKALIKES: Record<string, string> = { 0: 'o', 3: 'e', 4: 'a', '@': 'a', 5: 's', $: 's', 7: 't', '!': 'i' };
const fold = (text: string, one: string) => text.split('').map((c) => (c === '1' ? one : LOOKALIKES[c] ?? c)).join('');

function namesIn(name: string | undefined): string[] {
  const parts = (name ?? '').toLowerCase().split(/[^\p{L}\p{Nd}]+/u).filter(Boolean);
  return [...parts, parts.join('')].filter((n) => n.length >= SHORTEST_NAME);
}

function take(text: string, word: string, taken: boolean[]): boolean {
  let found = false;
  for (let at = text.indexOf(word); at >= 0; at = text.indexOf(word, at + word.length)) {
    if (taken.slice(at, at + word.length).every(Boolean)) continue;
    taken.fill(true, at, at + word.length);
    found = true;
  }
  return found;
}

function longestRunAt(text: string, at: number): number {
  let longest = 0;
  for (const run of runs()) {
    for (let start = 0; start < run.length; start++) {
      let n = 0;
      while (at + n < text.length && run[start + n] === text[at + n]) n++;
      longest = Math.max(longest, n);
    }
  }
  return longest;
}

function isAllRuns(text: string): boolean {
  const plain = text.replace(/[^\p{L}\p{Nd}]/gu, '');
  const beside = runsIn(plain).filter((inRun) => !inRun).length;
  return beside <= CHARACTERS_BESIDE_RUNS && plain.length > beside;
}

function runsIn(text: string): boolean[] {
  const marked = text.split('').map(() => false);
  for (let at = 0; at < text.length;) {
    const n = longestRunAt(text, at);
    if (n >= SHORTEST_RUN) marked.fill(true, at, at + n);
    at += n >= SHORTEST_RUN ? n : 1;
  }
  return marked;
}

/** What the server says to a password being set, or null when it takes it: the length, then whether it is obvious. */
export function refusePassword(password: string, username?: string, displayName?: string): string | null {
  if (password.length < 10) return 'Use a password of at least 10 characters.';
  const text = password.toLowerCase();
  if (new Set(text.split('')).size <= 2) return OBVIOUS.repeat;
  if (isAllRuns(text)) return OBVIOUS.run;
  const names = [...new Set([...namesIn(username), ...namesIn(displayName)])].sort(byLength);
  const expected = runsIn(text);
  for (const year of text.matchAll(/(?:19|20)[0-9]{2}/g)) expected.fill(true, year.index, year.index + 4);
  for (const one of 'il') {
    const folded = fold(text, one);
    const taken = text.split('').map(() => false);
    const named = names.filter((n) => take(folded, fold(n, one), taken)).length > 0;
    const known = words().filter((w) => take(folded, w, taken)).length;
    if (text.split('').filter((c, i) => !taken[i] && !expected[i] && !/\s/.test(c) && text[i - 1] !== c).length > MOST_ADDED) continue;
    const left = text.split('').filter((c, i) => !taken[i] && /\p{L}/u.test(c)).length;
    if (named && left < LETTERS_BESIDE_A_NAME) return OBVIOUS.name;
    if (known > 0 && known <= MOST_KNOWN_WORDS && left <= LETTERS_BESIDE_A_WORD) return OBVIOUS.word;
  }
  return null;
}
