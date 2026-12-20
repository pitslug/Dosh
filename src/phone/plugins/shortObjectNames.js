// Windows allows 260 characters in a path, and the compiler names each object file after the whole path of its source, which
// passes that from an ordinary folder. CMake shortens such names by itself when it builds for Windows but not when it builds for
// Android on Windows, so it is told the limit, less a little for what is written beside each file. (At 240 the release build has no room for a shortened name.) It changes nothing elsewhere: names under the limit stay as they are.
const { withAppBuildGradle } = require('expo/config-plugins');

const AT = /defaultConfig\s*\{\r?\n/;
module.exports = (config) => withAppBuildGradle(config, (made) => {
  const file = made.modResults;
  if (file.language !== 'groovy' || !AT.test(file.contents)) throw new Error('app/build.gradle is not the shape shortObjectNames.js knows.');
  file.contents = file.contents.replace(AT, (line) => `${line}        externalNativeBuild { cmake { arguments "-DCMAKE_OBJECT_PATH_MAX=250" } }\n`);
  return made;
});
