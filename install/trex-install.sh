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
#      The previous version is kept until the new one answers "trex version" and, when it is started by the
#      in-app updater, reports that its window is ready. If a step fails, the previous version is put back.
#   5. Links the "trex" command, and "trx" as a short alias for the same binary, into ~/.local/bin (and adds a menu entry on Linux).
# It never installs, changes or removes agents, and never needs administrator rights.
#
# Options: --uninstall [--purge] | --package <file> --sha256 <hash> [--wait-pid <pid>] | --no-launch
# --install-dir <absolute path> uses a custom app location without shell/menu integration.
# --from-folder <dir> (Linux) moves an installation made by the AGEX installer (identified by its install.json) to the T-Rex folder.
# --result-file <json> --log-file <log> --ready-file <json> are used by the in-app updater: where to record the outcome, a log of
# this run, and the file the new T-Rex writes once its window is open (the health check).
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
FROM_FOLDER=""
RESULT_FILE=""
LOG_FILE=""
READY_FILE=""
READY_TIMEOUT=180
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
    --from-folder) FROM_FOLDER="$2"; shift 2 ;;
    --result-file) RESULT_FILE="$2"; shift 2 ;;
    --log-file) LOG_FILE="$2"; shift 2 ;;
    --ready-file) READY_FILE="$2"; shift 2 ;;
    --ready-timeout) READY_TIMEOUT="$2"; shift 2 ;;
    *) echo "trex-install: unknown option $1" >&2; exit 2 ;;
  esac
done

if [ -n "$LOG_FILE" ]; then
  mkdir -p "$(dirname "$LOG_FILE")"
  # The updater starts this script and closes; everything this run prints goes to the log.
  exec >>"$LOG_FILE" 2>&1
  printf '\n== T-Rex installer %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ 2>/dev/null || true)"
fi

STEP="start"
TARGET_VERSION=""
FAIL_MESSAGE=""
INSTALLING=0
say() { printf '  %s\n' "$1"; }
fail() { FAIL_MESSAGE="$1"; printf 'T-Rex: %s\n' "$1" >&2; exit 1; }

# A backslash, a quote and a tab are escaped, and the remaining control characters are dropped: a path or a captured error line can carry them,
# and one of them used to leave a result file the app could not read at the moment it explains a failure.
json_string() {
  if [ -z "$1" ]; then printf 'null'; return 0; fi
  printf '"%s"' "$(printf '%s' "$1" | tr -d '\001-\010\013\014\016-\037' | tr -d '\r\n' | sed 's/\\/\\\\/g; s/"/\\"/g; s/	/\\t/g')"
}

# Records the outcome for the app, which shows it on its next start.
write_result() {
  [ -n "$RESULT_FILE" ] || return 0
  mkdir -p "$(dirname "$RESULT_FILE")" 2>/dev/null || return 0
  if [ "$1" = "true" ]; then failed_step="null"; else failed_step="$(json_string "$STEP")"; fi
  if printf '{"ok":%s,"version":%s,"failed_step":%s,"message":%s,"log_path":%s,"previous_dir":%s}\n' \
    "$1" "$(json_string "$TARGET_VERSION")" "$failed_step" "$(json_string "$2")" "$(json_string "$LOG_FILE")" "$(json_string "${3:-}")" > "$RESULT_FILE.tmp"; then
    mv -f "$RESULT_FILE.tmp" "$RESULT_FILE" || say "Could not write the update result."
  fi
}

OS="$(uname -s)"
LEGACY_MARKER=""
case "$OS" in
  Darwin) PLATFORM="osx"; APP_DIR="$HOME/Applications/T-Rex.app"; DATA_DIR="$HOME/Library/Application Support/Trex" ;;
  Linux) PLATFORM="linux"; APP_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/trex/app"; DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/trex" ;;
  *) fail "This installer supports macOS and Linux. On Windows use trex-install.ps1." ;;
esac
case "$(uname -m)" in
  arm64|aarch64) ARCH="arm64" ;;
  x86_64|amd64) ARCH="x64" ;;
  *) fail "Unsupported processor: $(uname -m)." ;;
esac
BIN_DIR="$HOME/.local/bin"
DESKTOP_FILE="${XDG_DATA_HOME:-$HOME/.local/share}/applications/trex.desktop"
LEGACY_DESKTOP_FILE="${XDG_DATA_HOME:-$HOME/.local/share}/applications/agex.desktop"
# The default location keeps the shell and menu integration even when the updater names it explicitly.
if [ -n "$LOCATION" ] && [ "$LOCATION" = "$APP_DIR" ]; then LOCATION=""; fi
if [ -n "$LOCATION" ]; then
  case "$LOCATION" in
    /|*/|*/../*|*/..|*/./*|*/.|//*) fail "Choose an absolute, non-root install directory." ;;
    /*) APP_DIR="$LOCATION" ;;
    *) fail "Choose an absolute install directory." ;;
  esac
  if [ "$PLATFORM" = "osx" ]; then
    case "$APP_DIR" in *.app) ;; *) fail "The macOS install path must end in .app." ;; esac
  fi
  [ "$PURGE" -eq 0 ] || fail "Custom installs cannot purge a user profile."
fi
if [ "$PLATFORM" = "osx" ]; then
  BIN_TARGET="$APP_DIR/Contents/MacOS/trex"; MARKER="$APP_DIR.install.json"; LEGACY_MARKER="$APP_DIR/Contents/Resources/install.json"
else
  BIN_TARGET="$APP_DIR/trex"; MARKER="$APP_DIR/install.json"
fi

owned_marker() {
  [ -f "$1" ] && [ ! -L "$1" ] && grep -Eq '"product"[[:space:]]*:[[:space:]]*"T-Rex"' "$1"
}

# An install record written by the T-Rex or the AGEX installer.
owned_any_marker() {
  [ -f "$1" ] && [ ! -L "$1" ] && grep -Eq '"product"[[:space:]]*:[[:space:]]*"(T-Rex|AGEX)"' "$1"
}

owned_install() {
  [ -d "$APP_DIR" ] && [ ! -L "$APP_DIR" ] && { owned_marker "$MARKER" || owned_marker "$LEGACY_MARKER"; }
}

require_closed() {
  # Escape the fixed install directory before using it in the process match.
  escaped="$(printf '%s' "$APP_DIR" | sed 's/[][\.^$*+?(){|\\]/\\&/g')"
  if command -v pgrep >/dev/null 2>&1 && pgrep -f "^$escaped/(Contents/MacOS/)?(T-Rex|trex)( |$)" >/dev/null; then
    fail "T-Rex is still running from $APP_DIR. Close it, then run the update again."
  fi
}

if [ "$UNINSTALL" -eq 1 ]; then
  echo "T-Rex uninstall"
  owned_install || fail "No T-Rex installation found in $APP_DIR."
  require_closed
  if [ -L "$BIN_DIR/trex" ] && [ "$(readlink "$BIN_DIR/trex")" = "$BIN_TARGET" ]; then rm -f "$BIN_DIR/trex"; say "Removed the trex command"; fi
  if [ -L "$BIN_DIR/trx" ] && [ "$(readlink "$BIN_DIR/trx")" = "$BIN_TARGET" ]; then rm -f "$BIN_DIR/trx"; fi
  if [ -L "$BIN_DIR/T-Rex" ] && [ "$(readlink "$BIN_DIR/T-Rex")" = "$(dirname "$BIN_TARGET")/T-Rex" ]; then rm -f "$BIN_DIR/T-Rex"; fi
  if [ -z "$LOCATION" ]; then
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
if command -v sha256sum >/dev/null 2>&1; then HASH="sha256sum"; elif command -v shasum >/dev/null 2>&1; then HASH="shasum -a 256"; else fail "sha256sum or shasum is required."; fi
case "$PACKAGE" in *-[0-9]*.[0-9]*.[0-9]*-*) TARGET_VERSION="$(basename "$PACKAGE" | sed 's/^[^-]*-\([0-9][0-9.]*\)-.*/\1/')" ;; esac

WORK="$(mktemp -d "${TMPDIR:-/tmp}/trex-install.XXXXXX")"
SWAP=""
MOVED_ASIDE=0
SWAPPED=0
APP_CLOSED=0
NEW_PID=""
RESTORED=""

# Starts a T-Rex app folder (or bundle) without waiting for it.
start_app() {
  if [ "$PLATFORM" = "osx" ]; then open "$1" 2>/dev/null || true
  elif [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ] && [ -x "$1/T-Rex" ]; then nohup "$1/T-Rex" >/dev/null 2>&1 &
  fi
}

# Puts the previous version back after a failed step, then records the result and starts the previous version again when the
# updater closed it. Runs from the EXIT trap, so every failure (fail or an unexpected error) goes through it.
finish() {
  code=$?
  set +e
  if [ "$code" -ne 0 ] && [ "$INSTALLING" -eq 1 ]; then
    message="${FAIL_MESSAGE:-The installer stopped unexpectedly (exit code $code).}"
    if [ "$SWAPPED" -eq 1 ]; then
      [ -n "$NEW_PID" ] && kill "$NEW_PID" 2>/dev/null
      mv "$APP_DIR" "$SWAP/failed" 2>/dev/null
      if [ "$MOVED_ASIDE" -eq 1 ] && mv "$SWAP/previous" "$APP_DIR"; then
        RESTORED="$APP_DIR"
        if [ "$PLATFORM" = "osx" ] && [ -f "$SWAP/previous.install.json" ]; then mv -f "$SWAP/previous.install.json" "$MARKER"; fi
      fi
    elif [ "$MOVED_ASIDE" -eq 1 ] && mv "$SWAP/previous" "$APP_DIR"; then RESTORED="$APP_DIR"
    elif [ -d "$APP_DIR" ]; then RESTORED="$APP_DIR"
    fi
    if [ -n "$SWAP" ] && [ -d "$SWAP/previous" ]; then RESTORED="$SWAP/previous"; message="$message The previous version is in $SWAP/previous."; fi
    [ -n "$RESTORED" ] && [ "$RESTORED" = "$APP_DIR" ] && { [ "$SWAPPED" -eq 1 ] || [ "$MOVED_ASIDE" -eq 1 ]; } && say "Put the previous version back in $APP_DIR"
    write_result false "$message" "$RESTORED"
    if [ "$APP_CLOSED" -eq 1 ] && [ "$LAUNCH" -eq 1 ]; then
      if [ -n "$FROM_FOLDER" ] && [ -d "$FROM_FOLDER" ]; then start_app "$FROM_FOLDER"; elif [ -n "$RESTORED" ]; then start_app "$RESTORED"; fi
    fi
  fi
  rm -rf "$WORK"
  # Preserve the old installation if recovery was interrupted or failed.
  if [ -n "$SWAP" ] && [ ! -e "$SWAP/previous" ]; then rm -rf "$SWAP"; fi
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
INSTALLING=1

STEP="close-app"
if [ -n "$WAIT_PID" ]; then
  i=0; while kill -0 "$WAIT_PID" 2>/dev/null && [ $i -lt 120 ]; do sleep 0.5; i=$((i+1)); done
  kill -0 "$WAIT_PID" 2>/dev/null && fail "T-Rex (process $WAIT_PID) did not close. Close it, then try the update again."
  APP_CLOSED=1
fi

# T-Rex release key (ECDSA P-256). Same key as UpdateService.ReleasePublicKeyPem in the app.
verify_release_signature() {
  command -v openssl >/dev/null 2>&1 || fail "openssl is required to verify the release signature."
  printf '%s\n' "-----BEGIN PUBLIC KEY-----" "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE0HGwIt5P09Hj/A4lKB0lE22kcBnk" "YQCYv1eYcF65np+mOzlDTxbs/d1qT9VmsIoo5NJ7GfEpvMWW022/HxbkGw==" "-----END PUBLIC KEY-----" > "$WORK/release-key.pem"
  openssl dgst -sha256 -verify "$WORK/release-key.pem" -signature "$2" "$1" >/dev/null 2>&1 \
    || fail "The release signature is not valid. The download may be altered; nothing was installed."
  say "Release signature verified"
}

# The download link of one named asset in release.json, or nothing when the release does not carry it.
asset_url() {
  grep -o "\"browser_download_url\": *\"[^\"]*/$1\"" "$WORK/release.json" | sed 's/.*"\(https[^"]*\)"/\1/' | head -n 1
}

# Downloads a URL to a file: curl when present (retries, resumes a cut download), else wget. "fetch -p" shows progress.
fetch() {
  progress=""; if [ "$1" = "-p" ]; then progress=1; shift; fi
  if command -v curl >/dev/null 2>&1; then
    if [ -n "$progress" ]; then curl -fL --retry 5 --retry-delay 3 --connect-timeout 30 -C - --progress-bar -H "User-Agent: T-Rex-Installer" "$1" -o "$2"
    else curl -fsSL --retry 5 --retry-delay 3 --connect-timeout 30 -H "User-Agent: T-Rex-Installer" "$1" -o "$2"; fi
  elif command -v wget >/dev/null 2>&1; then
    if [ -n "$progress" ]; then wget -c --tries=5 --timeout=30 -U T-Rex-Installer -O "$2" "$1"
    else wget -q --tries=5 --timeout=30 -U T-Rex-Installer -O "$2" "$1"; fi
  else
    return 127
  fi
}

ACTUAL=""
if [ -n "$FROM_FOLDER" ]; then
  STEP="verify"
  [ "$PLATFORM" = "linux" ] || fail "Moving an AGEX installation is supported on Linux only."
  case "$FROM_FOLDER" in /*) ;; *) fail "Choose an absolute folder to move from." ;; esac
  [ -d "$FROM_FOLDER" ] && [ ! -L "$FROM_FOLDER" ] || fail "$FROM_FOLDER is not a folder."
  [ "$FROM_FOLDER" != "$APP_DIR" ] || fail "The folder to move from is already the installation folder."
  # Only an existing installation (install.json from the AGEX or T-Rex installer) is moved; never an arbitrary folder.
  owned_any_marker "$FROM_FOLDER/install.json" || fail "$FROM_FOLDER is not an AGEX or T-Rex installation, so it was not moved."
else
  STEP="download"
  command -v curl >/dev/null 2>&1 || command -v wget >/dev/null 2>&1 || [ -n "$PACKAGE" ] || fail "curl or wget is required."
  if [ -n "$PACKAGE" ]; then
    [ -f "$PACKAGE" ] || fail "Package not found: $PACKAGE"
    FILE="$PACKAGE"
    NAME="$(basename "$PACKAGE")"
    STEP="verify"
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
    if fetch "$API" "$WORK/release.json"; then
      TAG="$(sed -n 's/.*"tag_name": *"\([^"]*\)".*/\1/p' "$WORK/release.json" | head -n 1)"
    else
      # The GitHub API limits unauthenticated calls per address (shared networks hit it first).
      # The public releases feed lists the same releases, newest first, without that limit.
      say "GitHub API unavailable; reading the releases feed instead"
      if [ "$VERSION" = "latest" ]; then
        fetch "https://github.com/$REPO/releases.atom" "$WORK/releases.atom" || fail "Could not find a T-Rex release at github.com/$REPO."
        TAG="$(grep -o "/releases/tag/v[0-9][^\"<]*" "$WORK/releases.atom" | head -n 1 | sed 's|.*/tag/||')"
      else
        TAG="v${VERSION#v}"
      fi
      : > "$WORK/release.json"
    fi
    [ -n "$TAG" ] || fail "The release information could not be read."
    VER="${TAG#v}"
    TARGET_VERSION="$VER"
    # The release publishes the same package under the versioned name and the friendly download name; either one installs.
    if [ "$PLATFORM" = "osx" ]; then
      NAME="trex-$VER-osx-$ARCH.zip"; ALT_NAME="T-Rex-macos-$ARCH.tar.gz"
    else
      NAME="trex-$VER-linux-$ARCH.tar.gz"; ALT_NAME="T-Rex-linux-$ARCH.tar.gz"
    fi
    PRIMARY_NAME="$NAME"
    URL="$(asset_url "$NAME")"
    if [ -z "$URL" ]; then
      URL="$(asset_url "$ALT_NAME")"
      if [ -n "$URL" ]; then NAME="$ALT_NAME"; say "This release carries the package as $NAME"; fi
    fi
    SUMS_URL="$(grep -o "\"browser_download_url\": *\"[^\"]*/$TAG/SHA256SUMS.txt\"" "$WORK/release.json" | sed 's/.*"\(https[^"]*\)"/\1/' | head -n 1)"
    if [ ! -s "$WORK/release.json" ]; then
      URL="https://github.com/$REPO/releases/download/$TAG/$NAME"
      SUMS_URL="https://github.com/$REPO/releases/download/$TAG/SHA256SUMS.txt"
    fi
    [ -n "$URL" ] || fail "Release $TAG has no package for $PLATFORM-$ARCH (looked for $NAME and $ALT_NAME)."
    [ -n "$SUMS_URL" ] || fail "Release $TAG has no checksum file, so it will not be installed."
    say "Downloading T-Rex $TAG for $PLATFORM-$ARCH..."
    FILE="$WORK/$NAME"
    if ! fetch -p "$URL" "$FILE"; then
      # A hand-made or renamed release can carry the package under the friendly name only.
      if [ "$NAME" = "$ALT_NAME" ]; then fail "Download failed for $NAME."; fi
      ALT_URL="${URL%/*}/$ALT_NAME"
      rm -f "$FILE"
      if fetch -p "$ALT_URL" "$FILE"; then
        NAME="$ALT_NAME"; URL="$ALT_URL"; say "Downloaded $NAME instead"
      else
        fail "Download failed: neither $PRIMARY_NAME nor $ALT_NAME could be downloaded from $TAG."
      fi
    fi
    fetch "$SUMS_URL" "$WORK/SHA256SUMS.txt" || fail "Checksum download failed."
    # Authenticity first: a checksum file from the same place as the package does not prove who published it.
    fetch "$SUMS_URL.sig" "$WORK/SHA256SUMS.txt.sig" || fail "Release $TAG has no signed checksum file, so it will not be installed."
    STEP="verify"
    verify_release_signature "$WORK/SHA256SUMS.txt" "$WORK/SHA256SUMS.txt.sig"
    EXPECTED="$(grep " \*\{0,1\}$NAME\$" "$WORK/SHA256SUMS.txt" | head -n 1 | cut -d ' ' -f 1)"
  fi

  [ -n "$EXPECTED" ] || fail "$NAME is not listed in SHA256SUMS.txt."
  ACTUAL="$($HASH "$FILE" | cut -d ' ' -f 1)"
  [ "$(printf '%s' "$ACTUAL" | tr 'A-F' 'a-f')" = "$(printf '%s' "$EXPECTED" | tr 'A-F' 'a-f')" ] || fail "Checksum mismatch for $NAME. The download may be damaged or altered; nothing was installed."
  say "Checksum verified"
fi

STEP="extract"
if [ -e "$APP_DIR" ] || [ -L "$APP_DIR" ]; then
  owned_install || fail "$APP_DIR exists and is not an owned installation."
fi
if [ "$PLATFORM" = "osx" ] && { [ -e "$MARKER" ] || [ -L "$MARKER" ]; }; then
  owned_marker "$MARKER" || fail "$MARKER exists and is not a T-Rex install record."
fi
PARENT="$(dirname "$APP_DIR")"
mkdir -p "$PARENT"
SWAP="$(mktemp -d "$PARENT/.trex-install.XXXXXX")"
if [ -n "$FROM_FOLDER" ]; then
  cp -R "$FROM_FOLDER" "$SWAP/payload"
  # The compatibility programs and the AGEX install record are not part of a T-Rex installation.
  rm -f "$SWAP/payload/agex" "$SWAP/payload/AgexDesktop" "$SWAP/payload/install.json"
  SOURCE_KIND="migrated:$FROM_FOLDER"
else
  STAGE="$WORK/stage"
  mkdir -p "$STAGE"
  case "$NAME" in
    *.zip) if command -v ditto >/dev/null 2>&1; then ditto -x -k "$FILE" "$STAGE"; else unzip -q "$FILE" -d "$STAGE"; fi ;;
    *.tar.gz) tar -xzf "$FILE" -C "$STAGE" ;;
    *) fail "Unknown package type: $NAME" ;;
  esac
  if [ "$PLATFORM" = "osx" ]; then SOURCE="$STAGE/T-Rex.app"; elif [ -d "$STAGE/trex" ]; then SOURCE="$STAGE/trex"; else SOURCE="$STAGE/agex"; fi
  [ -d "$SOURCE" ] || fail "The package layout is not what this installer expects."
  mv "$SOURCE" "$SWAP/payload"
  [ "$PLATFORM" = "osx" ] || rm -f "$SWAP/payload/agex" "$SWAP/payload/AgexDesktop" "$SWAP/payload/install.json"
  SOURCE_KIND="package"
fi
if [ "$PLATFORM" = "osx" ]; then
  EXE_DIR="$SWAP/payload/Contents/MacOS"
  STAGED_MARKER="$SWAP/install.json"
else
  EXE_DIR="$SWAP/payload"
  STAGED_MARKER="$EXE_DIR/install.json"
fi
# Archives made on Windows do not carry the execute bit.
chmod +x "$EXE_DIR/T-Rex" "$EXE_DIR/trex" 2>/dev/null || true
[ -x "$EXE_DIR/T-Rex" ] && [ -x "$EXE_DIR/trex" ] && [ -f "$EXE_DIR/VERSION" ] || fail "The package is missing an executable or VERSION."
VERSION_INSTALLED="$(tr -d '[:space:]' < "$EXE_DIR/VERSION")"
printf '%s' "$VERSION_INSTALLED" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+$' || fail "The package specifies an invalid version."
TARGET_VERSION="$VERSION_INSTALLED"
printf '{"product":"T-Rex","version":"%s","runtime":"%s-%s","sha256":"%s","source":"%s"}\n' "$VERSION_INSTALLED" "$PLATFORM" "$ARCH" "$ACTUAL" "$SOURCE_KIND" > "$STAGED_MARKER"

STEP="close-processes"
require_closed

STEP="swap"
if [ -d "$APP_DIR" ]; then mv "$APP_DIR" "$SWAP/previous"; MOVED_ASIDE=1; fi
if [ "$PLATFORM" = "osx" ] && [ -f "$MARKER" ]; then cp -p "$MARKER" "$SWAP/previous.install.json"; fi
mv "$SWAP/payload" "$APP_DIR" || fail "Could not activate the new installation."
SWAPPED=1
if [ "$PLATFORM" = "osx" ]; then
  # The marker lives outside the signed app bundle.
  mv -f "$STAGED_MARKER" "$MARKER" || fail "Could not record the install."
fi
say "Installed T-Rex $VERSION_INSTALLED to $APP_DIR"

# The new version must answer before the old one is removed.
STEP="check-new-version"
"$BIN_TARGET" version > "$WORK/version.out" 2>&1 &
probe=$!
i=0; while kill -0 "$probe" 2>/dev/null && [ $i -lt 120 ]; do sleep 0.5; i=$((i+1)); done
if kill -0 "$probe" 2>/dev/null; then kill "$probe" 2>/dev/null || true; fail "The new trex command did not answer."; fi
if wait "$probe"; then probe_code=0; else probe_code=$?; fi
if [ "$probe_code" -ne 0 ] || ! grep -Fq "$VERSION_INSTALLED" "$WORK/version.out"; then
  fail "The new version did not start correctly (trex version exited with code $probe_code)."
fi
say "The new version answers: $(head -n 1 "$WORK/version.out")"

STEP="path"
# "trex", "trx" and "T-Rex" all open the app, for the default and for a custom location. A link that already points here, a dangling link and
# a link to another T-Rex binary (an older install) are replaced; a file or a link to anything else is left alone.
link_command() {
  dest="$BIN_DIR/$1"
  if [ -L "$dest" ]; then
    case "$(basename "$(readlink "$dest")")" in
      trex|T-Rex|trx) ;;
      *) [ -e "$dest" ] && { say "Keep existing $dest. Use $2 for this installation."; return 0; } ;;
    esac
  elif [ -e "$dest" ]; then
    say "Keep existing $dest. Use $2 for this installation."; return 0
  fi
  ln -sfn "$2" "$dest" && say "The $1 command is in $BIN_DIR"
}
mkdir -p "$BIN_DIR"
link_command trex "$BIN_TARGET"
# The same binary under a shorter name: nothing about it differs, so a person who types either gets the same app.
link_command trx "$BIN_TARGET"
link_command T-Rex "$(dirname "$BIN_TARGET")/T-Rex"
# True when a line the shell would actually read puts BIN_DIR on PATH. A comment, a disabled line, or a longer path that merely contains the
# folder is not an entry: the folder must sit between separators, the same rule the Windows installer applies to whole segments.
profile_puts_bin_dir_on_path() {
  [ -f "$1" ] || return 1
  awk -v dir="$BIN_DIR" -v quote="'" '
    {
      line = $0
      sub(/^[ \t]+/, "", line)
      if (line ~ /^#/ || index(line, "PATH") == 0) next
      start = 1
      while ((found = index(substr(line, start), dir)) > 0) {
        at = start + found - 1
        before = at > 1 ? substr(line, at - 1, 1) : ""
        after = substr(line, at + length(dir), 1)
        if ((before == ":" || before == "\"" || before == quote || before == "=") &&
            (after == ":" || after == "\"" || after == quote || after == "" || after == " ")) { print "yes"; exit }
        start = at + length(dir)
      }
    }
  ' "$1" | grep -q yes
}

# New terminals find the commands only when BIN_DIR is on PATH: add it to the startup file the user's own shell reads, once (a marked line,
# never a rewrite). A shell this installer does not know is told the exact line to add instead of being given a file it never reads.
PATH_READY=0
case ":$PATH:" in
  *":$BIN_DIR:"*) PATH_READY=1 ;;
  *)
    SHELL_NAME="$(basename "${SHELL:-sh}")"
    PROFILE_FILE=""
    case "$SHELL_NAME" in
      zsh) PROFILE_FILE="$HOME/.zshrc"; PROFILE_LINE="export PATH=\"$BIN_DIR:\$PATH\"" ;;
      bash)
        if [ "$PLATFORM" = "osx" ]; then PROFILE_FILE="$HOME/.bash_profile"; else PROFILE_FILE="$HOME/.bashrc"; fi
        PROFILE_LINE="export PATH=\"$BIN_DIR:\$PATH\"" ;;
      fish) PROFILE_FILE="${XDG_CONFIG_HOME:-$HOME/.config}/fish/config.fish"; PROFILE_LINE="set -gx PATH \"$BIN_DIR\" \$PATH" ;;
      sh|dash) PROFILE_FILE="$HOME/.profile"; PROFILE_LINE="export PATH=\"$BIN_DIR:\$PATH\"" ;;
      *) say "This installer does not edit the startup file of $SHELL_NAME." ;;
    esac
    if [ -z "$PROFILE_FILE" ]; then
      say "Add this line to your shell's startup file to use the trex command: export PATH=\"$BIN_DIR:\$PATH\""
    else
      mkdir -p "$(dirname "$PROFILE_FILE")"
      if profile_puts_bin_dir_on_path "$PROFILE_FILE"; then
        PATH_READY=1
        say "$BIN_DIR is already on PATH in $PROFILE_FILE"
      else
        printf '\n# Added by the T-Rex installer: the trex and T-Rex commands\n%s\n' "$PROFILE_LINE" >> "$PROFILE_FILE" || say "Could not write $PROFILE_FILE"
        if profile_puts_bin_dir_on_path "$PROFILE_FILE"; then
          PATH_READY=1
          say "Added $BIN_DIR to PATH in $PROFILE_FILE (open a new terminal to use trex)"
        fi
      fi
    fi
    ;;
esac
[ "$PATH_READY" -eq 1 ] || say "The trex command is not on PATH yet. Use $BIN_DIR/trex until you add it."
if [ "$PLATFORM" = "linux" ] && [ -z "$LOCATION" ]; then
  STEP="shortcut"
  mkdir -p "$(dirname "$DESKTOP_FILE")"
  printf '[Desktop Entry]\nType=Application\nName=T-Rex\nComment=T-Rex AI workspace\nExec="%s"\nIcon=%s\nCategories=Development;\nTerminal=false\n' "$APP_DIR/T-Rex" "$APP_DIR/trex.png" > "$DESKTOP_FILE"
  say "Added T-Rex to your applications menu"
fi

if [ "$LAUNCH" -eq 1 ]; then
  STEP="launch"
  [ -z "$READY_FILE" ] || rm -f "$READY_FILE"
  launched=0
  if [ "$PLATFORM" = "osx" ]; then open "$APP_DIR" 2>/dev/null && launched=1
  elif [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then nohup "$APP_DIR/T-Rex" >/dev/null 2>&1 & NEW_PID=$!; launched=1
  fi
  if [ "$launched" -eq 1 ] && [ -n "$READY_FILE" ]; then
    # Health check: the new T-Rex writes the ready file with its version once its window is open (and, on Linux, stays running).
    STEP="health-check"
    waited=0
    until [ -f "$READY_FILE" ] && grep -Eq "\"version\"[[:space:]]*:[[:space:]]*\"$VERSION_INSTALLED\"" "$READY_FILE"; do
      if [ -n "$NEW_PID" ] && ! kill -0 "$NEW_PID" 2>/dev/null; then fail "The new version closed right after it started."; fi
      [ "$waited" -lt $((READY_TIMEOUT * 2)) ] || fail "The new version started but did not report that it was ready within $READY_TIMEOUT seconds."
      sleep 0.5; waited=$((waited + 1))
    done
    say "The new version is running"
  fi
fi

STEP="cleanup"
KEPT=""
if [ -d "$SWAP/previous" ]; then
  if rm -rf "$SWAP/previous" 2>/dev/null || rm -rf "$SWAP/previous" 2>/dev/null; then say "Removed the previous version"
  else KEPT="$SWAP/previous"; say "Could not remove the previous version yet; it stays in $KEPT."; fi
fi
rm -f "$SWAP/previous.install.json"

# Retire the installation that was moved (Linux): its folder, its agex command and its menu entry. Only owned files are touched.
if [ -n "$FROM_FOLDER" ] && owned_any_marker "$FROM_FOLDER/install.json"; then
  if [ -L "$BIN_DIR/agex" ]; then
    case "$(readlink "$BIN_DIR/agex")" in "$FROM_FOLDER"/*) rm -f "$BIN_DIR/agex" ;; esac
  fi
  if [ ! -e "$BIN_DIR/agex" ]; then
    printf '#!/bin/sh\necho "agex is now trex" >&2\nexec "%s" "$@"\n' "$BIN_TARGET" > "$BIN_DIR/agex" && chmod +x "$BIN_DIR/agex" && say "The agex command now forwards to trex"
  fi
  if [ -f "$LEGACY_DESKTOP_FILE" ] && grep -Fq "$FROM_FOLDER/" "$LEGACY_DESKTOP_FILE"; then rm -f "$LEGACY_DESKTOP_FILE"; fi
  if rm -rf "$FROM_FOLDER" 2>/dev/null; then say "Removed the old AGEX installation ($FROM_FOLDER)"; else say "Could not remove $FROM_FOLDER; T-Rex no longer uses it."; fi
fi

INSTALLING=0
echo "T-Rex $VERSION_INSTALLED is installed."
if [ "$PLATFORM" = "osx" ]; then
  # A version-tag release is signed with a Developer ID and notarized; the same check the release smoke job runs. The warning belongs only on a
  # bundle that carries no Developer ID signature, otherwise it teaches users to click through Gatekeeper.
  if command -v codesign >/dev/null 2>&1 && codesign -dv --verbose=2 "$APP_DIR" 2>&1 | grep -q '^Authority=Developer ID Application'; then
    say "T-Rex.app is signed with a Developer ID."
  else
    say "This build is not signed with a Developer ID. If macOS says it cannot check T-Rex for malicious software, open it once with right-click > Open (see docs/INSTALL.md)."
  fi
fi
write_result true "T-Rex $VERSION_INSTALLED is installed." "$KEPT"
