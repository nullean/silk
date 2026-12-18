#!/usr/bin/env bash
# Write the winget manifests for a published release: packaging/winget/*.yaml with the version and the sha256s the release's
# SHA256SUMS carries, into <out-dir>/ (three files named by PackageIdentifier). microsoft/winget-pkgs wants exactly these three
# (no singleton manifest), under manifests/n/Nullean/Silk/<version>/.
#
#   build/winget-manifest.sh 0.5.0 out/                                 reads SHA256SUMS from the release
#   SHA256SUMS_FILE=./SHA256SUMS build/winget-manifest.sh 0.5.0 out/    reads a local file (no network)
# Runs on bash 3.2.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
version="${1:?usage: build/winget-manifest.sh <version> <out-dir>}"
version="${version#v}"
out="${2:?usage: build/winget-manifest.sh <version> <out-dir>}"
release="https://github.com/nullean/silk/releases/download/$version"

if [ -n "${SHA256SUMS_FILE:-}" ]; then sums="$(cat "$SHA256SUMS_FILE")"; else sums="$(curl -fsSL "$release/SHA256SUMS")"; fi
sha_for() {
  local file="silk-$version-$1" sha
  sha="$(printf '%s\n' "$sums" | awk -v f="$file" '$2 == f { print $1 }')"
  [[ "$sha" =~ ^[0-9a-f]{64}$ ]] || { echo "winget-manifest: no sha256 for $file in v$version's SHA256SUMS" >&2; exit 1; }
  # winget compares InstallerSha256 case-insensitively, but the repository's own tooling writes it upper case.
  printf '%s' "$sha" | tr a-f A-F
}
win_x64="$(sha_for win-x64.zip)"
win_arm64="$(sha_for win-arm64.zip)"

mkdir -p "$out"
for template in "$root"/packaging/winget/*.yaml; do
  # The templates' header comment is about the template; the written file has none.
  sed -e '/^# TEMPLATE:/,/^[^#]/{/^#/d;}' \
    -e "s/__VERSION__/$version/g" \
    -e "s/__SHA256_WIN_X64__/$win_x64/" \
    -e "s/__SHA256_WIN_ARM64__/$win_arm64/" \
    "$template" >"$out/$(basename "$template")"
done
if grep -q '__[A-Z0-9_]*__' "$out"/*.yaml; then
  echo "winget-manifest: unfilled placeholder left in the manifests" >&2
  exit 1
fi
echo "winget-manifest: wrote $(ls "$out" | tr '\n' ' ')to $out"
