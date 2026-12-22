#!/usr/bin/env sh
# Release asset names, in one place.
#
#   tools/release-names.sh bridge <version> <dist>   check that every Windows and Linux runtime has its legacy archive agex-<version>-<rid>
#   tools/release-names.sh check  <version> <dist>   fail when any expected archive is missing, is not what installs of the earlier
#                                                    product need, is a legacy name with no compatibility package (macOS), or
#                                                    (when SHA256SUMS.txt exists) is not listed in it
#
# Installs of the earlier product (AGEX) look for exactly "agex-<version>-<rid>.zip" (tar.gz on Linux) and run their own installer,
# which never changes. On Windows and Linux that installer needs agex/AgexDesktop programs, so the build makes a real compatibility
# package there (tools/New-CompatPackage.ps1). macOS has none: the AGEX installer expects AGEX.app, and the signed T-Rex.app cannot
# be renamed without a new signature. A copy of the T-Rex archive under the legacy name would download and verify but never install,
# so no macOS legacy name is published.
# Every name is listed in SHA256SUMS.txt and covered by its signature.
set -eu

mode="${1:?usage: release-names.sh bridge|check <version> <dist>}"
version="${2:?version required}"
dist="${3:?dist folder required}"

RUNTIMES="win-x64 win-arm64 osx-arm64 osx-x64 linux-x64 linux-arm64"
# Earlier asset prefixes (migration only). The current prefix is "trex".
LEGACY_PREFIXES="agex"
# Runtimes whose legacy archive is a compatibility package built by tools/New-CompatPackage.ps1.
COMPAT_RUNTIMES="win-x64 win-arm64 linux-x64 linux-arm64"

extension() {
  case "$1" in linux-*) echo "tar.gz" ;; *) echo "zip" ;; esac
}

is_compat() {
  case " $COMPAT_RUNTIMES " in *" $1 "*) return 0 ;; *) return 1 ;; esac
}

# The files an AGEX installer requires, as they appear in the archive listing.
compat_entries() {
  case "$1" in
    win-*) echo "agex.exe AgexDesktop.exe trex.exe T-Rex.exe VERSION install/trex-install.ps1" ;;
    linux-*) echo "agex/agex agex/AgexDesktop agex/trex agex/T-Rex agex/VERSION agex/install/trex-install.sh" ;;
  esac
}

list_archive() {
  case "$1" in
    *.zip)
      if command -v unzip >/dev/null 2>&1; then
        unzip -Z1 "$1" | tr '\\' '/'
      elif listing=$(tar -tf "$1" 2>/dev/null); then
        # bsdtar reads zip, and the Windows runner ships it as tar.
        printf '%s\n' "$listing" | tr '\\' '/'
      else
        # Last resort: .NET's zip API through Windows PowerShell. Never the Archive module:
        # on windows-2025 its Expand-Archive calls a three-argument ExtractToDirectory overload
        # the image's .NET does not have, so it throws instead of extracting.
        dir=$(mktemp -d)
        # Windows PowerShell does not read the shell's /tmp path, so both paths go to it in Windows form.
        win_zip=$1; win_dir=$dir
        if command -v cygpath >/dev/null 2>&1; then win_zip=$(cygpath -w "$1"); win_dir=$(cygpath -w "$dir"); fi
        powershell -NoProfile -Command "Add-Type -AssemblyName System.IO.Compression.FileSystem; [System.IO.Compression.ZipFile]::ExtractToDirectory('$win_zip', '$win_dir')" >/dev/null
        (cd "$dir" && find . -type f | sed 's|^\./||' | tr '\\' '/')
        rm -rf "$dir"
      fi
      ;;
    # Read from stdin: some tar builds treat "C:/..." in -f as a remote host.
    *.tar.gz) tar -tzf - < "$1" | sed 's|^\./||' ;;
  esac
}

expected() {
  for rid in $RUNTIMES; do
    ext=$(extension "$rid")
    echo "trex-$version-$rid.$ext"
    is_compat "$rid" || continue
    for prefix in $LEGACY_PREFIXES; do echo "$prefix-$version-$rid.$ext"; done
  done
}

case "$mode" in
  bridge)
    for rid in $RUNTIMES; do
      ext=$(extension "$rid")
      source="$dist/trex-$version-$rid.$ext"
      [ -f "$source" ] || { echo "Missing $source; cannot publish its legacy names." >&2; exit 1; }
      is_compat "$rid" || continue
      for prefix in $LEGACY_PREFIXES; do
        target="$dist/$prefix-$version-$rid.$ext"
        [ -f "$target" ] || { echo "Missing compatibility package $target (tools/New-CompatPackage.ps1 builds it)." >&2; exit 1; }
      done
    done
    ;;
  check)
    missing=0
    for name in $(expected); do
      if [ ! -f "$dist/$name" ]; then echo "Missing release asset: $name" >&2; missing=1; continue; fi
      if [ -f "$dist/SHA256SUMS.txt" ] && ! awk -v n="$name" '($2 == n || $2 == "*" n) && $1 ~ /^[0-9a-f]+$/ && length($1) == 64 { found = 1 } END { exit !found }' "$dist/SHA256SUMS.txt"; then
        echo "Release asset not listed in SHA256SUMS.txt: $name" >&2; missing=1
      fi
    done
    # The file most people on Windows download.
    if [ ! -f "$dist/T-Rex-Setup.exe" ]; then echo "Missing release asset: T-Rex-Setup.exe" >&2; missing=1
    elif [ -f "$dist/SHA256SUMS.txt" ] && ! grep -q '[ *]T-Rex-Setup\.exe$' "$dist/SHA256SUMS.txt"; then
      echo "Release asset not listed in SHA256SUMS.txt: T-Rex-Setup.exe" >&2; missing=1
    fi
    for rid in $RUNTIMES; do
      ext=$(extension "$rid")
      for prefix in $LEGACY_PREFIXES; do
        legacy="$dist/$prefix-$version-$rid.$ext"
        [ -f "$legacy" ] || continue
        if ! is_compat "$rid"; then
          # No compatibility package exists for this runtime, so the legacy installer cannot install anything under this name.
          echo "Legacy asset $prefix-$version-$rid.$ext must not be published: no compatibility package exists for $rid." >&2; missing=1
        else
          # A compatibility package must carry what the AGEX installer checks and starts, and the T-Rex installer that moves it.
          listing="$(list_archive "$legacy")"
          for entry in $(compat_entries "$rid"); do
            printf '%s\n' "$listing" | grep -Fqx "$entry" || { echo "Compatibility package $prefix-$version-$rid.$ext lacks $entry" >&2; missing=1; }
          done
        fi
      done
    done
    [ "$missing" -eq 0 ] || exit 1
    echo "All $(expected | wc -l | tr -d ' ') expected release archives are present."
    ;;
  *) echo "Unknown mode: $mode" >&2; exit 2 ;;
esac
