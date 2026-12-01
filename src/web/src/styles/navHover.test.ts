import { describe, expect, it } from 'vitest';

/**
 * The navigation link for the page you are on is dark text on white. A hover rule that turned every link white hid its
 * word. jsdom does not apply hover, so the rule is checked from the file on disk.
 */
describe('navigation link hover', () => {
  it('never turns the current page link white, which would hide its word on its white background', async () => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const app = fs.readFileSync(`${cwd}/src/styles/app.css`, 'utf8');
    const layout = fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');

    // The current link is white with dark text.
    expect(layout).toMatch(/\.nav nav a\[aria-current\] \{[^}]*background: #fff;[^}]*color: var\(--ink\)/);
    // Every hover rule that sets a nav link white leaves the current one out.
    const whiteOnHover = [...app.matchAll(/([^{}]*\.nav nav a[^{}]*:hover[^{}]*)\{[^}]*color: #fff/g)].map((m) => m[1]);
    expect(whiteOnHover.length).toBeGreaterThan(0);
    for (const selector of whiteOnHover) expect(selector).toContain('a:not([aria-current]):hover');
  });
});
