import { readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import { restatesPlainRowRule } from '../../web/src/register/plainRowRule';

/**
 * The website's files the app shares (docs/SPEC.md 4.41). One is added here only with a reason in the spec: each must work with
 * no browser and no React, because it is also the app's.
 */
const SHARED = ['api/types', 'api/api', 'api/http', 'money', 'dates', 'labels', 'refresh', 'budget/logic', 'budget/text', 'budget/fundChoices', 'register/entry', 'register/lists', 'register/logic', 'phoneSite'];
const WEB = resolve(__dirname, '../../web/src');
const imports = (file: string) => [...readFileSync(file, 'utf8').matchAll(/(?:\bfrom\s+|^import\s+|\bimport\(|\brequire\()['"]([^'"\n]+)['"]\)?;?\s*$/gm)].map((m) => m[1]!);
const under = (dir: string): string[] => readdirSync(dir, { withFileTypes: true })
  .flatMap((f) => (f.isDirectory() ? under(join(dir, f.name)) : /\.tsx?$/.test(f.name) && !/\.test\./.test(f.name) ? [join(dir, f.name)] : []));

describe('what the app shares with the website', () => {
  it('is only the listed files', () => {
    const used = [resolve(__dirname, '../App.tsx'), ...under(__dirname)].flatMap((file) => imports(file).filter((i) => i.startsWith('.')).map((i) => resolve(dirname(file), i)))
      .filter((path) => !relative(WEB, path).startsWith('..')).map((path) => relative(WEB, path).replace(/\\/g, '/'));
    expect(used.length).toBeGreaterThan(0);
    expect(used.filter((path) => !SHARED.includes(path))).toEqual([]);
  });
  it('asks for nothing only a browser has, but for the one default the app replaces', () => {
    for (const name of SHARED) {
      const code = readFileSync(join(WEB, `${name}.ts`), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|\s)\/\/.*$/gm, '').split(/\r?\n/);
      const asks = code.filter((l) => /(?<![\w.'"-])(window|document|localStorage|sessionStorage|navigator|location|history|self)\s*[.[(]/.test(l)).map((l) => l.trim());
      expect({ name, asks }).toEqual({ name, asks: name === 'api/http' ? ['const onUnauthorised = options.onUnauthorised ?? (() => window.location.assign(signInUrl(window.location)));'] : [] });
    }
  });
  it('leads to no other file of the website and to no package', () => {
    for (const name of SHARED) {
      const file = join(WEB, `${name}.ts`);
      const led = imports(file).map((i) => (i.startsWith('.') ? relative(WEB, resolve(dirname(file), i)).replace(/\\/g, '/') : i));
      expect({ name, led: led.filter((i) => !SHARED.includes(i)) }).toEqual({ name, led: [] });
    }
  });
  it('is asked, never said again: a plain loan row takes no category', () => {
    const own = [resolve(__dirname, '../App.tsx'), ...under(__dirname)];
    expect(own.length).toBeGreaterThan(10);
    for (const file of own) expect({ file, says: restatesPlainRowRule.exec(readFileSync(file, 'utf8'))?.[0] ?? null }).toEqual({ file, says: null });
  });
});
