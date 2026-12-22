// app.json holds the app's settings (and `version.mjs phone` writes its version there). The phone version on the web is served
// under /phone/ (docs/SPEC.md 4.44), so the base path is set only for its export, by `npm run export:web` (scripts/export-web.js),
// never for Android's builds.
module.exports = ({ config }) => (process.env.PHONE_WEB_EXPORT === '1'
  ? { ...config, experiments: { ...config.experiments, baseUrl: '/phone' } }
  : config);
