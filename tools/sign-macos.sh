#!/bin/sh
# Signs T-Rex on macOS.
#
#   tools/sign-macos.sh app <path/to/T-Rex.app> [--unsigned]
#   tools/sign-macos.sh dmg <path/to/trex.dmg> [--unsigned]
#
# A signed build needs MACOS_SIGN_IDENTITY (a "Developer ID Application: ..."
# identity in the keychain); the app is signed with the hardened runtime. The
# DMG is notarized and the ticket stapled, which needs APPLE_ID, APPLE_TEAM_ID
# and APPLE_APP_PASSWORD. When any of them is missing the script fails and names
# it: a build that was meant to be signed never passes with an ad-hoc signature.
#
# --unsigned is the only way to build without them. It is for development
# builds: the app gets an ad-hoc signature (Apple Silicon needs one to run it at
# all), nothing is notarized, and the output says "UNSIGNED".
set -eu
MODE="${1:-}"
TARGET="${2:-}"
UNSIGNED=""
if [ "${3:-}" = "--unsigned" ]; then UNSIGNED=1; fi
HERE="$(cd "$(dirname "$0")" && pwd)"
ENTITLEMENTS="$HERE/macos-entitlements.plist"

if [ "$MODE" != "app" ] && [ "$MODE" != "dmg" ] || [ -z "$TARGET" ]; then
  echo "usage: sign-macos.sh app|dmg <path> [--unsigned]" >&2
  exit 2
fi

fail() {
  echo "Signing failed: $1 Set the signing credentials, or pass --unsigned for an unsigned development build." >&2
  exit 1
}

if [ -n "$UNSIGNED" ]; then
  IDENTITY="-"
else
  IDENTITY="${MACOS_SIGN_IDENTITY:-}"
  if [ -z "$IDENTITY" ]; then fail "MACOS_SIGN_IDENTITY is not set."; fi
  if [ "$IDENTITY" = "-" ]; then fail "MACOS_SIGN_IDENTITY is '-', which is an ad-hoc signature, not a Developer ID identity."; fi
fi

sign() {
  if [ "$IDENTITY" = "-" ]; then
    # A file can arrive already signed, and codesign refuses to replace that
    # signature when the timestamp inside it no longer matches the file's own
    # dates ("timestamps differ by N seconds - check your system clock"). The
    # fix is to drop the old signature first, not to touch the clock. A file
    # that carries no signature is fine: this line just fails and moves on.
    codesign --remove-signature "$1" 2>/dev/null || true
    codesign --force --sign - "$1"
  else codesign --force --timestamp --options runtime --entitlements "$ENTITLEMENTS" --sign "$IDENTITY" "$1"; fi
}

if [ "$MODE" = "app" ]; then
  # Contents/MacOS also holds .NET data files (runtimeconfig, deps.json, ...),
  # which codesign treats as nested code: sign every file there first, and
  # the main executable last, through the bundle.
  MAIN="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$TARGET/Contents/Info.plist")"
  find "$TARGET/Contents/MacOS" -type f ! -path "$TARGET/Contents/MacOS/$MAIN" | while read -r file; do sign "$file"; done
  sign "$TARGET"
  codesign --verify --deep --strict "$TARGET"
  if [ -n "$UNSIGNED" ]; then echo "UNSIGNED development build: $TARGET has an ad-hoc signature only. Do not publish it."
  else echo "Signed $TARGET with the Developer ID identity."; fi
else
  if [ -n "$UNSIGNED" ]; then
    echo "UNSIGNED development build: $TARGET is not signed or notarized. Do not publish it."
    exit 0
  fi
  missing=""
  for name in APPLE_ID APPLE_TEAM_ID APPLE_APP_PASSWORD; do
    eval "value=\${$name:-}"
    if [ -z "$value" ]; then missing="$missing $name"; fi
  done
  if [ -n "$missing" ]; then fail "notarization credentials not set:$missing."; fi
  codesign --force --timestamp --sign "$IDENTITY" "$TARGET"
  xcrun notarytool submit "$TARGET" --apple-id "$APPLE_ID" --team-id "$APPLE_TEAM_ID" --password "$APPLE_APP_PASSWORD" --wait
  xcrun stapler staple "$TARGET"
  echo "Signed, notarized and stapled $TARGET."
fi
