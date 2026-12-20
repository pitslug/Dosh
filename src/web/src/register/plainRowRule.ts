/**
 * For tests only: the shapes that say again what `plainRowTakesNoCategory` (entry.ts) says once, "a loan, and not a transfer". The
 * website's guard reads the website with it and the phone app's reads the app (SPEC 4.41).
 */
const NOT_A_TRANSFER = String.raw`(?:(?<!!)!(?!!)\s*\(?\s*[\w.?]*\b(?:transferAccountId|to)\b(?![\w.?]*\s*[=!]==?)|\b(?:[\w.?]*transferAccountId|to)\s*===?\s*(?:null|undefined)\b)`;
const WINDOW = String.raw`[^;\n]{0,80}?`;
export const restatesPlainRowRule = new RegExp(String.raw`'loan'${WINDOW}${NOT_A_TRANSFER}|${NOT_A_TRANSFER}${WINDOW}'loan'`);
