#!/usr/bin/env bash
# Builds the Android app's APK (docs/SPEC.md 4.41), the same for a release, a test build and a pull request:
#
#   bash .github/scripts/phone-pack.sh <version> <folder>
#
# writes <folder>/Dosh-<version>.apk. It needs Node 24, a JDK, ANDROID_HOME and `npm ci` already run in src/phone. The APK carries
# the Android template's public test signature, which proves nothing: phone-sign.sh puts the owner's in its place, in a job that
# runs none of this. Nothing here reads a secret. It changes src/phone/app.json, so locally run it in a copy of the tree.
set -euo pipefail
version="$1"; mkdir -p "$2"; out="$(cd "$2" && pwd)"
cd "$(dirname "$0")/../.."
node .github/scripts/version.mjs phone "$version"
cd src/phone
export CI=1 EXPO_NO_TELEMETRY=1
node node_modules/expo/bin/cli prebuild --platform android --clean --no-install
cd android
# Phones only: the two ARM kinds. PHONE_ABIS adds another to try the APK on an emulator.
./gradlew app:assembleRelease "-PreactNativeArchitectures=${PHONE_ABIS:-arm64-v8a,armeabi-v7a}" --console=plain --no-daemon
apk=app/build/outputs/apk/release/app-release.apk
# None of the invented data the tests use is in the app. The first words prove that its text can be read at all.
unzip -p "$apk" assets/index.android.bundle > "$out/bundle"
grep -aq 'Ready to approve' "$out/bundle" || { echo "::error::The app's own words were not found in its bundle."; exit 1; }
if grep -aqE 'Harvest Lane Grocer|contract\.json' "$out/bundle"; then echo "::error::The tests' invented data is in the app."; exit 1; fi
rm "$out/bundle"
# It asks for what docs/SPEC.md 4.41 names and nothing a package brought along.
tools="$(ls -d "$ANDROID_HOME"/build-tools/* | sort -V | tail -1)"
asks="$("$tools/aapt2" dump permissions "$apk" | sed -nE "s/^uses-permission: name='([^']+)'.*$/\1/p" | sort | tr '\n' ' ')"
[ "$asks" = "android.permission.INTERNET android.permission.REQUEST_INSTALL_PACKAGES io.github.pitslug.dosh.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION " ] || { echo "::error::The app asks for other permissions than it should: $asks"; exit 1; }
cp "$apk" "$out/Dosh-$version.apk"
ls -l "$out/Dosh-$version.apk"
