// Single sign-on ends with the phone's browser opening the app at an address (docs/SPEC.md 4.41). When Android closed the app
// while the browser was open, it makes the activity again from how it first opened and then hands it that address through
// onNewIntent, before Expo has finished starting, and Expo drops it (ReactActivityDelegateWrapper, SDK 58). Keeping the new
// intent as the activity's own lets `Linking.getInitialURL()` read it once the app's code runs. The Android project is
// generated, so this is added as it is made.
const { withMainActivity } = require('expo/config-plugins');

const ADDED = `
  override fun onNewIntent(intent: android.content.Intent) {
    setIntent(intent)
    super.onNewIntent(intent)
  }
`;

module.exports = (config) => withMainActivity(config, (made) => {
  const file = made.modResults;
  const at = /class MainActivity\s*:\s*ReactActivity\(\)\s*\{\n/.exec(file.contents.replace(/\r\n/g, '\n'));
  if (file.language !== 'kt' || !at || /\bonNewIntent\b/.test(file.contents)) throw new Error('MainActivity is not the shape keepNewIntent.js knows: check whether Expo now keeps a new intent itself.');
  const text = file.contents.replace(/\r\n/g, '\n');
  const end = at.index + at[0].length;
  file.contents = text.slice(0, end) + ADDED.slice(1) + '\n' + text.slice(end);
  return made;
});
