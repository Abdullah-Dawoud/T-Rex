#!/bin/sh
# T-Rex installer for macOS and Linux (per user, no sudo).
#
# One-command install:
#   curl -fsSL https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.sh | sh
#
# What it does:
#   1. Detects macOS or Linux and the processor (Apple Silicon/arm64 or x64).
#   2. Downloads the T-Rex package, SHA256SUMS.txt and its signature from GitHub Releases, and
#      verifies the signature with T-Rex's release key (openssl) before trusting any checksum.
#   3. Verifies the package's SHA-256. Stops on any mismatch; nothing is extracted before that.
#   4. macOS: installs T-Rex.app to ~/Applications. Linux: installs to ~/.local/share/trex.
#   5. Links the "trex" command into ~/.local/bin (and adds a menu entry on Linux).
# It never installs, changes or removes agents, and never needs administrator rights.
#
# Options: --uninstall [--purge] | --package <file> --sha256 <hash> [--wait-pid <pid>] | --no-launch
# --install-dir <absolute path> uses a custom app location without shell/menu integration.
set -eu

REPO="${AGEX_REPOSITORY:-Abdullah-Dawoud/T-rex}"
VERSION="latest"
PACKAGE=""
EXPECTED=""
WAIT_PID=""
UNINSTALL=0
PURGE=0
LAUNCH=1
LOCATION=""
while [ $# -gt 0 ]; do
  case "$1" in
    --version) VERSION="$2"; shift 2 ;;
    --package) PACKAGE="$2"; shift 2 ;;
    --sha256) EXPECTED="$2"; shift 2 ;;
    --wait-pid) WAIT_PID="$2"; shift 2 ;;
    --uninstall) UNINSTALL=1; shift ;;
    --purge) PURGE=1; shift ;;
    --no-launch) LAUNCH=0; shift ;;
    --install-dir) LOCATION="$2"; shift 2 ;;
    *) echo "trex-install: unknown option $1" >&2; exit 2 ;;
  esac
done

say() { printf '  %s\n' "$1"; }
fail() { printf 'T-Rex: %s\n' "$1" >&2; exit 1; }

OS="$(uname -s)"
LEGACY_MARKER=""
case "$OS" in
  Darwin) PLATFORM="osx"; APP_DIR="$HOME/Applications/T-Rex.app"; BIN_TARGET="$APP_DIR/Contents/MacOS/trex"; DATA_DIR="$HOME/Library/Application Support/Trex"; MARKER="$APP_DIR.install.json"; LEGACY_MARKER="$APP_DIR/Contents/Resources/install.json" ;;
  Linux) PLATFORM="linux"; APP_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/trex/app"; BIN_TARGET="$APP_DIR/trex"; DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/trex"; MARKER="$APP_DIR/install.json" ;;
  *) fail "This installer supports macOS and Linux. On Windows use trex-install.ps1." ;;
esac
case "$(uname -m)" in
  arm64|aarch64) ARCH="arm64" ;;
  x86_64|amd64) ARCH="x64" ;;
  *) fail "Unsupported processor: $(uname -m)." ;;
esac
BIN_DIR="$HOME/.local/bin"
DESKTOP_FILE="${XDG_DATA_HOME:-$HOME/.local/share}/applications/trex.desktop"
if [ -n "$LOCATION" ]; then
  case "$LOCATION" in
    /|*/|*/../*|*/..|*/./*|*/.|//*) fail "Choose an absolute, non-root install directory." ;;
    /*) APP_DIR="$LOCATION" ;;
    *) fail "Choose an absolute install directory." ;;
  esac
  if [ "$PLATFORM" = "osx" ]; then
    case "$APP_DIR" in *.app) ;; *) fail "The macOS install path must end in .app." ;; esac
    MARKER="$APP_DIR.install.json"
    LEGACY_MARKER="$APP_DIR/Contents/Resources/install.json"
  else
    MARKER="$APP_DIR/install.json"
  fi
  [ "$PURGE" -eq 0 ] || fail "Custom installs cannot purge a user profile."
fi

owned_marker() {
  [ -f "$1" ] && [ ! -L "$1" ] && grep -Eq '"product"[[:space:]]*:[[:space:]]*"(T-Rex|T-Rex)"' "$1"
}

owned_install() {
  [ -d "$APP_DIR" ] && [ ! -L "$APP_DIR" ] && { owned_marker "$MARKER" || owned_marker "$LEGACY_MARKER"; }
}

require_closed() {
  # Escape the fixed install directory before using it in the process match.
  escaped="$(printf '%s' "$APP_DIR" | sed 's/[][\.^$*+?(){|\\]/\\&/g')"
  if command -v pgrep >/dev/null 2>&1 && pgrep -f "^$escaped/(Contents/MacOS/)?(T-Rex|trex)( |$)" >/dev/null; then
    fail "Close running T-Rex tasks before continuing."
  fi
}

if [ "$UNINSTALL" -eq 1 ]; then
  echo "T-Rex uninstall"
  owned_install || fail "No T-Rex installation found in $APP_DIR."
  require_closed
  if [ -z "$LOCATION" ]; then
    if [ -L "$BIN_DIR/trex" ] && [ "$(readlink "$BIN_DIR/trex")" = "$BIN_TARGET" ]; then rm -f "$BIN_DIR/trex"; say "Removed the trex command"; fi
    [ -f "$DESKTOP_FILE" ] && rm -f "$DESKTOP_FILE"
    rm -f "$HOME/Library/LaunchAgents/com.agex.desktop.plist" "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/trex.desktop" 2>/dev/null || true
  fi
  rm -rf "$APP_DIR"
  if [ "$PLATFORM" = "osx" ] && owned_marker "$MARKER"; then rm -f "$MARKER"; fi
  say "Removed $APP_DIR"
  if [ "$PURGE" -eq 1 ]; then
    rm -rf "$DATA_DIR" "$HOME/Library/Logs/T-Rex" "$HOME/Library/Caches/T-Rex" "${XDG_STATE_HOME:-$HOME/.local/state}/trex" "${XDG_CACHE_HOME:-$HOME/.cache}/trex" 2>/dev/null || true
    say "Removed T-Rex settings and history"
  else
    say "Your T-Rex settings and history were kept (use --purge to remove them)."
  fi
  echo "T-Rex was removed. Your agents and projects were not touched."
  exit 0
fi

echo "T-Rex installer"
say "$OS $ARCH"
command -v curl >/dev/null 2>&1 || fail "curl is required."
if command -v sha256sum >/dev/null 2>&1; then HASH="sha256sum"; elif command -v shasum >/dev/null 2>&1; then HASH="shasum -a 256"; else fail "sha256sum or shasum is required."; fi

if [ -n "$WAIT_PID" ]; then
  i=0; while kill -0 "$WAIT_PID" 2>/dev/null && [ $i -lt 60 ]; do sleep 1; i=$((i+1)); done
fi

WORK="$(mktemp -d "${TMPDIR:-/tmp}/trex-install.XXXXXX")"
SWAP=""
cleanup() {
  rm -rf "$WORK"
  # Preserve the old installation if recovery was interrupted or failed.
  if [ -n "$SWAP" ] && [ ! -e "$SWAP/previous" ]; then rm -rf "$SWAP"; fi
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# T-Rex release key (ECDSA P-256). Same key as UpdateService.ReleasePublicKeyPem in the app.
verify_release_signature() {
  command -v openssl >/dev/null 2>&1 || fail "openssl is required to verify the release signature."
  printf '%s\n' "-----BEGIN PUBLIC KEY-----" "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE0HGwIt5P09Hj/A4lKB0lE22kcBnk" "YQCYv1eYcF65np+mOzlDTxbs/d1qT9VmsIoo5NJ7GfEpvMWW022/HxbkGw==" "-----END PUBLIC KEY-----" > "$WORK/release-key.pem"
  openssl dgst -sha256 -verify "$WORK/release-key.pem" -signature "$2" "$1" >/dev/null 2>&1 \
    || fail "The release signature is not valid. The download may be altered; nothing was installed."
  say "Release signature verified"
}

if [ -n "$PACKAGE" ]; then
  [ -f "$PACKAGE" ] || fail "Package not found: $PACKAGE"
  FILE="$PACKAGE"
  NAME="$(basename "$PACKAGE")"
  if [ -z "$EXPECTED" ]; then
    SUMS="$(dirname "$PACKAGE")/SHA256SUMS.txt"
    [ -f "$SUMS" ] || fail "SHA256SUMS.txt not found, so the package cannot be verified."
    # A local checksum list proves authenticity only with T-Rex's signature beside it.
    [ -f "$SUMS.sig" ] || fail "SHA256SUMS.txt is not signed. Pass --sha256 with a hash from a trusted source, or use the signed release files."
    verify_release_signature "$SUMS" "$SUMS.sig"
    EXPECTED="$(grep " \*\{0,1\}$NAME\$" "$SUMS" | head -n 1 | cut -d ' ' -f 1)"
  fi
else
  # "latest" includes pre-releases: /releases lists the newest first (drafts are never visible here).
  if [ "$VERSION" = "latest" ]; then API="https://api.github.com/repos/$REPO/releases?per_page=1"; else API="https://api.github.com/repos/$REPO/releases/tags/v${VERSION#v}"; fi
  if curl -fsSL -H "User-Agent: T-Rex-Installer" "$API" -o "$WORK/release.json"; then
    TAG="$(sed -n 's/.*"tag_name": *"\([^"]*\)".*/\1/p' "$WORK/release.json" | head -n 1)"
  else
    # The GitHub API limits unauthenticated calls per address (shared networks hit it first).
    # The public releases feed lists the same releases, newest first, without that limit.
    say "GitHub API unavailable; reading the releases feed instead"
    if [ "$VERSION" = "latest" ]; then
      curl -fsSL "https://github.com/$REPO/releases.atom" -o "$WORK/releases.atom" || fail "Could not find a T-Rex release at github.com/$REPO."
      TAG="$(grep -o "/releases/tag/v[0-9][^\"<]*" "$WORK/releases.atom" | head -n 1 | sed 's|.*/tag/||')"
    else
      TAG="v${VERSION#v}"
    fi
    : > "$WORK/release.json"
  fi
  [ -n "$TAG" ] || fail "The release information could not be read."
  VER="${TAG#v}"
  if [ "$PLATFORM" = "osx" ]; then NAME="trex-$VER-osx-$ARCH.zip"; else NAME="trex-$VER-linux-$ARCH.tar.gz"; fi
  URL="$(grep -o "\"browser_download_url\": *\"[^\"]*/$NAME\"" "$WORK/release.json" | sed 's/.*"\(https[^"]*\)"/\1/' | head -n 1)"
  SUMS_URL="$(grep -o "\"browser_download_url\": *\"[^\"]*/$TAG/SHA256SUMS.txt\"" "$WORK/release.json" | sed 's/.*"\(https[^"]*\)"/\1/' | head -n 1)"
  if [ ! -s "$WORK/release.json" ]; then
    URL="https://github.com/$REPO/releases/download/$TAG/$NAME"
    SUMS_URL="https://github.com/$REPO/releases/download/$TAG/SHA256SUMS.txt"
  fi
  [ -n "$URL" ] || fail "Release $TAG has no package for $PLATFORM-$ARCH ($NAME)."
  [ -n "$SUMS_URL" ] || fail "Release $TAG has no checksum file, so it will not be installed."
  say "Downloading T-Rex $TAG for $PLATFORM-$ARCH..."
  FILE="$WORK/$NAME"
  curl -fL --progress-bar "$URL" -o "$FILE" || fail "Download failed."
  curl -fsSL "$SUMS_URL" -o "$WORK/SHA256SUMS.txt" || fail "Checksum download failed."
  # Authenticity first: a checksum file from the same place as the package does not prove who published it.
  curl -fsSL "$SUMS_URL.sig" -o "$WORK/SHA256SUMS.txt.sig" || fail "Release $TAG has no signed checksum file, so it will not be installed."
  verify_release_signature "$WORK/SHA256SUMS.txt" "$WORK/SHA256SUMS.txt.sig"
  EXPECTED="$(grep " \*\{0,1\}$NAME\$" "$WORK/SHA256SUMS.txt" | head -n 1 | cut -d ' ' -f 1)"
fi

[ -n "$EXPECTED" ] || fail "$NAME is not listed in SHA256SUMS.txt."
ACTUAL="$($HASH "$FILE" | cut -d ' ' -f 1)"
[ "$(printf '%s' "$ACTUAL" | tr 'A-F' 'a-f')" = "$(printf '%s' "$EXPECTED" | tr 'A-F' 'a-f')" ] || fail "Checksum mismatch for $NAME. The download may be damaged or altered; nothing was installed."
say "Checksum verified"

STAGE="$WORK/stage"
mkdir -p "$STAGE"
case "$NAME" in
  *.zip) if command -v ditto >/dev/null 2>&1; then ditto -x -k "$FILE" "$STAGE"; else unzip -q "$FILE" -d "$STAGE"; fi ;;
  *.tar.gz) tar -xzf "$FILE" -C "$STAGE" ;;
  *) fail "Unknown package type: $NAME" ;;
esac
if [ "$PLATFORM" = "osx" ]; then SOURCE="$STAGE/T-Rex.app"; else SOURCE="$STAGE/trex"; fi
[ -d "$SOURCE" ] || fail "The package layout is not what this installer expects."

if [ -e "$APP_DIR" ] || [ -L "$APP_DIR" ]; then
  owned_install || fail "$APP_DIR exists and is not an owned installation."
fi
if [ "$PLATFORM" = "osx" ] && { [ -e "$MARKER" ] || [ -L "$MARKER" ]; }; then
  owned_marker "$MARKER" || fail "$MARKER exists and is not a T-Rex install record."
fi
require_closed
PARENT="$(dirname "$APP_DIR")"
mkdir -p "$PARENT"
SWAP="$(mktemp -d "$PARENT/.trex-install.XXXXXX")"
mv "$SOURCE" "$SWAP/payload"
if [ "$PLATFORM" = "osx" ]; then
  EXE_DIR="$SWAP/payload/Contents/MacOS"
  STAGED_MARKER="$SWAP/install.json"
else
  EXE_DIR="$SWAP/payload"
  STAGED_MARKER="$EXE_DIR/install.json"
fi
[ -x "$EXE_DIR/T-Rex" ] && [ -x "$EXE_DIR/trex" ] && [ -f "$EXE_DIR/VERSION" ] || fail "The package is missing an executable or VERSION."
VERSION_INSTALLED="$(cat "$EXE_DIR/VERSION")"
printf '%s' "$VERSION_INSTALLED" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+$' || fail "The package specifies an invalid version."
printf '{"product":"T-Rex","version":"%s","runtime":"%s-%s","sha256":"%s"}\n' "$VERSION_INSTALLED" "$PLATFORM" "$ARCH" "$ACTUAL" > "$STAGED_MARKER"
if [ -d "$APP_DIR" ]; then mv "$APP_DIR" "$SWAP/previous"; fi
if ! mv "$SWAP/payload" "$APP_DIR"; then
  if [ -d "$SWAP/previous" ]; then mv "$SWAP/previous" "$APP_DIR" || fail "Restore the previous installation from $SWAP/previous."; fi
  fail "Could not activate the new installation."
fi
if [ "$PLATFORM" = "osx" ] && ! mv -f "$STAGED_MARKER" "$MARKER"; then
  # The marker lives outside the signed app bundle.
  mv "$APP_DIR" "$SWAP/payload" || fail "Could not record the install. Previous files may remain in $SWAP."
  if [ -d "$SWAP/previous" ]; then mv "$SWAP/previous" "$APP_DIR" || fail "Restore the previous installation from $SWAP/previous."; fi
  fail "Could not record the install."
fi
if [ -d "$SWAP/previous" ]; then rm -rf "$SWAP/previous"; fi
say "Installed T-Rex $VERSION_INSTALLED to $APP_DIR"

if [ -z "$LOCATION" ]; then
  mkdir -p "$BIN_DIR"
  if [ ! -e "$BIN_DIR/trex" ] || { [ -L "$BIN_DIR/trex" ] && [ "$(readlink "$BIN_DIR/trex")" = "$BIN_TARGET" ]; }; then
    ln -sf "$BIN_TARGET" "$BIN_DIR/trex"
    say "The trex command is in $BIN_DIR"
  else
    say "Keep existing launcher at $BIN_DIR/trex. Use $BIN_TARGET for this installation."
  fi
fi
if [ "$PLATFORM" = "linux" ] && [ -z "$LOCATION" ]; then
  mkdir -p "$(dirname "$DESKTOP_FILE")"
  printf '[Desktop Entry]\nType=Application\nName=T-Rex\nComment=T-Rex AI workspace\nExec="%s"\nIcon=%s\nCategories=Development;\nTerminal=false\n' "$APP_DIR/T-Rex" "$APP_DIR/trex.png" > "$DESKTOP_FILE"
  say "Added T-Rex to your applications menu"
fi

echo "T-Rex is installed."
if [ "$PLATFORM" = "osx" ]; then
  say "This build may be unsigned. If macOS says it cannot check T-Rex for malicious software, open it once with right-click > Open (see docs/INSTALL.md)."
fi
if [ "$LAUNCH" -eq 1 ]; then
  if [ "$PLATFORM" = "osx" ]; then open "$APP_DIR" 2>/dev/null || true
  elif [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then nohup "$APP_DIR/T-Rex" >/dev/null 2>&1 &
  fi
fi
