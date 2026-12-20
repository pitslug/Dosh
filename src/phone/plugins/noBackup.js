// The session cookie and the saved address stay on this phone (docs/SPEC.md 4.41). `allowBackup: false` stops Android's cloud
// backup; since Android 12 a move to a new phone asks these rules instead, so both are told to take nothing.
const { withAndroidManifest, withDangerousMod } = require('expo/config-plugins');
const { mkdirSync, writeFileSync } = require('node:fs');
const { join } = require('node:path');

const DOMAINS = ['root', 'file', 'database', 'sharedpref', 'external', 'device_root', 'device_file', 'device_database', 'device_sharedpref'];
const none = DOMAINS.map((d) => `    <exclude domain="${d}" path="." />`).join('\n');
const RULES = `<?xml version="1.0" encoding="utf-8"?>
<data-extraction-rules>
  <cloud-backup>
${none}
  </cloud-backup>
  <device-transfer>
${none}
  </device-transfer>
</data-extraction-rules>
`;

module.exports = (config) => withDangerousMod(withAndroidManifest(config, (made) => {
  const app = made.modResults.manifest.application?.[0];
  if (!app) throw new Error('The Android manifest has no application to set the backup rules on.');
  app.$['android:dataExtractionRules'] = '@xml/data_extraction_rules';
  return made;
}), ['android', (made) => {
  const dir = join(made.modRequest.platformProjectRoot, 'app/src/main/res/xml');
  mkdirSync(dir, { recursive: true });
  writeFileSync(join(dir, 'data_extraction_rules.xml'), RULES);
  return made;
}]);
