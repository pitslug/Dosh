// The oldest Android the app installs on: Android 10, API 29 (owner, 21 December 2026). Older phones use the website. Below 29
// an archive's signers are read through calls that differ by version (Android 9 needs GET_SIGNATURES as well), so the update
// check (docs/SPEC.md 4.41, Update) would need paths nobody tests. Set before Expo's root plugin, which only fills in what is unset.
const { withProjectBuildGradle } = require('expo/config-plugins');

const MIN_SDK = 29;
const AT = /apply plugin: "expo-root-project"/;
module.exports = (config) => withProjectBuildGradle(config, (made) => {
  const file = made.modResults;
  if (!AT.test(file.contents)) throw new Error('build.gradle is not the shape minSdk.js knows.');
  if (!file.contents.includes('ext.minSdkVersion')) file.contents = file.contents.replace(AT, (line) => `ext.minSdkVersion = ${MIN_SDK}\n${line}`);
  return made;
});
module.exports.MIN_SDK = MIN_SDK;
