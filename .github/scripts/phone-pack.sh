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
# The updater's check of what it installs (src/phone/src/apkCheck.ts) is in it: without the module it would refuse every update.
# R8 renames its classes, so it is found by the name it registers (modules/archive-check).
unzip -p "$apk" 'classes*.dex' > "$out/dex"
grep -aq 'ArchiveCheck' "$out/dex" || { echo "::error::The module that checks a downloaded update is not in the app."; exit 1; }
rm "$out/dex"
# It installs only on Android 10 and later (src/phone/plugins/minSdk.js): the update check reads signers in the way that version allows.
min="$("$tools/aapt2" dump badging "$apk" | sed -nE "s/^(min)?[sS]dkVersion:'([0-9]+)'.*$/\2/p" | head -1)"
[ "$min" = "29" ] || { echo "::error::The app's oldest Android is API $min, not 29 (Android 10)."; exit 1; }
# It keeps nothing for a backup or a move to a new phone, takes no debugger and no plain HTTP (no cleartext flag and no network
# config that could allow it), and nothing in it is open to other apps but its own page, and androidx's profile receiver, which
# asks for DUMP: only Android itself and adb's shell hold that.
"$tools/aapt2" dump xmltree --file AndroidManifest.xml "$apk" > "$out/manifest"
wrong="$(awk '
  function done() {
    if (kind != "" && open && !(kind == "activity" && name == "io.github.pitslug.dosh.MainActivity") && !(kind == "receiver" && name == "androidx.profileinstaller.ProfileInstallReceiver" && perm == "android.permission.DUMP")) print kind " " name " is open to other apps."
    kind = ""
  }
  function quoted() { match($0, /="[^"]*"/); return substr($0, RSTART + 2, RLENGTH - 3) }
  / E: / { done(); if ($2 ~ /^(activity|activity-alias|service|receiver|provider)$/) { kind = $2; name = ""; open = 0; perm = "" } }
  kind != "" && name == "" && /:name\(0x01010003\)=/ { name = quoted() }
  kind != "" && /:exported\(0x01010010\)=/ { open = $0 !~ /=false$/ }
  kind != "" && /:permission\(0x01010006\)=/ { perm = quoted() }
  /:(debuggable|usesCleartextTraffic)\(0x[0-9a-f]+\)=/ && !/=false$/ { match($0, /:[A-Za-z]+\(/); print substr($0, RSTART + 1, RLENGTH - 2) " is not false." }
  /:allowBackup\(0x[0-9a-f]+\)=false$/ { kept = 1 }
  /:dataExtractionRules\(0x[0-9a-f]+\)=/ { rules = 1 }
  /:networkSecurityConfig\(0x[0-9a-f]+\)=/ { print "It names a networkSecurityConfig, which could let plain HTTP in." }
  END { done(); if (!kept) print "allowBackup is not set false."; if (!rules) print "It names no dataExtractionRules." }
' "$out/manifest")"
rm "$out/manifest"
[ -z "$wrong" ] || { echo "::error::The app's manifest is not as it should be: $(echo "$wrong" | tr '\n' ' ')"; exit 1; }
cp "$apk" "$out/Dosh-$version.apk"
ls -l "$out/Dosh-$version.apk"
