#!/usr/bin/env bash
# Open a pull request on microsoft/winget-pkgs for a published release: the manifests (build/winget-manifest.sh) pushed as a
# branch to a fork and proposed from there. Works for the first version and for updates alike.
#
#   WINGET_PKGS_TOKEN=… build/submit-winget.sh 0.5.0
#   WINGET_DRY_RUN=1 SHA256SUMS_FILE=./SHA256SUMS build/submit-winget.sh 0.5.0    clone and write the manifests, push nothing
# The token is a classic personal access token with public_repo (fine-grained tokens cannot push to a fork for this), and
# the fork is nullean/winget-pkgs (override with WINGET_FORK). Runs on bash 3.2.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
version="${1:?usage: build/submit-winget.sh <version>}"
version="${version#v}"
# The script changes directory into the clone, so a relative checksums file must be made absolute first.
if [ -n "${SHA256SUMS_FILE:-}" ]; then
  SHA256SUMS_FILE="$(cd "$(dirname "$SHA256SUMS_FILE")" && pwd)/$(basename "$SHA256SUMS_FILE")"
  export SHA256SUMS_FILE
fi
dry="${WINGET_DRY_RUN:-}"
token=""
[ -n "$dry" ] || token="${WINGET_PKGS_TOKEN:?set WINGET_PKGS_TOKEN (a classic PAT with public_repo)}"
fork="${WINGET_FORK:-nullean/winget-pkgs}"
fork_owner="${fork%%/*}"
package_dir="manifests/n/Nullean/Silk"
branch="Nullean.Silk-$version"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# winget-pkgs is huge: take only this package's folder, and no blobs until they are needed.
git clone --quiet --depth 1 --filter=blob:none --sparse https://github.com/microsoft/winget-pkgs.git "$work/repo"
cd "$work/repo"
git sparse-checkout set "$package_dir"
if [ -d "$package_dir/$version" ]; then
  echo "submit-winget: winget-pkgs already has Nullean.Silk $version"
  exit 0
fi
if [ -d "$package_dir" ] && [ -n "$(ls "$package_dir")" ]; then title="New version: Nullean.Silk version $version"; else title="New package: Nullean.Silk version $version"; fi

"$root/build/winget-manifest.sh" "$version" "$package_dir/$version"
if [ -n "$dry" ]; then
  echo "submit-winget: dry run: '$title' would add:"
  ls -la "$package_dir/$version"
  exit 0
fi
git checkout --quiet -b "$branch"
git add "$package_dir/$version"
git -c user.name="silk release" -c user.email="41898282+github-actions[bot]@users.noreply.github.com" commit --quiet -m "$title"
git push --quiet "https://x-access-token:$token@github.com/$fork.git" "$branch"

body="$work/body.md"
{
  echo "$title, generated from https://github.com/nullean/silk/releases/tag/$version by the release workflow (build/submit-winget.sh)."
  echo
  echo "The installers are the win-x64 and win-arm64 zips of that release, each holding silk.exe as a portable app."
} >"$body"
GH_TOKEN="$token" gh pr create --repo microsoft/winget-pkgs --base master --head "$fork_owner:$branch" \
  --title "$title" --body-file "$body"
