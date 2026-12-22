// `npm run export:web`: the web version's export (docs/SPEC.md 4.44), with the base path /phone that app.config.js gives only
// here. A script rather than an inline variable, so it runs the same on Windows and Linux.
const { spawnSync } = require('node:child_process');

const run = spawnSync('npx expo export --platform web --output-dir dist-web', {
  stdio: 'inherit',
  shell: true,
  env: { ...process.env, PHONE_WEB_EXPORT: '1' },
});
process.exit(run.status ?? 1);
