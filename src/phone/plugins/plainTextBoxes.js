// The app draws its own text boxes. Android's draws a line under its text, which `underlineColorAndroid: transparent` takes away
// only some of the time, so the theme gives a text box no background at all.
const { AndroidConfig, withAndroidStyles } = require('expo/config-plugins');

module.exports = (config) => withAndroidStyles(config, (made) => {
  made.modResults = AndroidConfig.Styles.assignStylesValue(made.modResults, { add: true, parent: AndroidConfig.Styles.getAppThemeGroup(), name: 'android:editTextBackground', value: '@android:color/transparent' });
  return made;
});
