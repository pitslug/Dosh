// Android keeps a picture of every app for the list of recent ones, and this one's would show a household's figures
// (docs/SPEC.md 4.41). From Android 13 an app may ask for a blank one; before that the only way also forbids the person's own
// screenshots, so older phones are left as they are.
const { withMainActivity } = require('expo/config-plugins');

const AT = /super\.onCreate\((?:null|savedInstanceState)\)\r?\n/;
module.exports = (config) => withMainActivity(config, (made) => {
  const file = made.modResults;
  if (!AT.test(file.contents)) throw new Error('MainActivity is not the shape noRecentsPicture.js knows.');
  file.contents = file.contents.replace(AT, (line) => `${line}    if (android.os.Build.VERSION.SDK_INT >= 33) setRecentsScreenshotEnabled(false)\n`);
  return made;
});
