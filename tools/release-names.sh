#!/usr/bin/env sh
# Release asset names, in one place.
#
#   tools/release-names.sh bridge <version> <dist>   copy each trex-<version>-<rid> archive to its legacy name agex-<version>-<rid>
#   tools/release-names.sh check  <version> <dist>   fail when any expected archive is missing, or (when SHA256SUMS.txt exists) not listed in it
#
# Installs of the earlier product (AGEX) look for exactly "agex-<version>-<rid>.zip" (tar.gz on Linux) and never change, so every release
# publishes the same bytes under both names. Both names are listed in SHA256SUMS.txt and covered by its signature.
set -eu

mode="${1:?usage: release-names.sh bridge|check <version> <dist>}"
version="${2:?version required}"
dist="${3:?dist folder required}"

RUNTIMES="win-x64 win-arm64 osx-arm64 osx-x64 linux-x64 linux-arm64"
# Earlier asset prefixes (migration only). The current prefix is "trex".
LEGACY_PREFIXES="agex"

extension() {
  case "$1" in linux-*) echo "tar.gz" ;; *) echo "zip" ;; esac
}

expected() {
  for rid in $RUNTIMES; do
    ext=$(extension "$rid")
    echo "trex-$version-$rid.$ext"
    for prefix in $LEGACY_PREFIXES; do echo "$prefix-$version-$rid.$ext"; done
  done
}

case "$mode" in
  bridge)
    for rid in $RUNTIMES; do
      ext=$(extension "$rid")
      source="$dist/trex-$version-$rid.$ext"
      [ -f "$source" ] || { echo "Missing $source; cannot publish its legacy names." >&2; exit 1; }
      for prefix in $LEGACY_PREFIXES; do cp "$source" "$dist/$prefix-$version-$rid.$ext"; done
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
    # A legacy copy must be byte-identical to the archive it bridges.
    for rid in $RUNTIMES; do
      ext=$(extension "$rid")
      for prefix in $LEGACY_PREFIXES; do
        if [ -f "$dist/trex-$version-$rid.$ext" ] && [ -f "$dist/$prefix-$version-$rid.$ext" ] \
          && ! cmp -s "$dist/trex-$version-$rid.$ext" "$dist/$prefix-$version-$rid.$ext"; then
          echo "Legacy asset differs from its source: $prefix-$version-$rid.$ext" >&2; missing=1
        fi
      done
    done
    [ "$missing" -eq 0 ] || exit 1
    echo "All $(expected | wc -l | tr -d ' ') expected release archives are present."
    ;;
  *) echo "Unknown mode: $mode" >&2; exit 2 ;;
esac
