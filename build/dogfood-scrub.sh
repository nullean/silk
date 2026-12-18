#!/usr/bin/env bash
# Fails when a folder about to be uploaded holds something that looks like a credential. Prints the file and the kind, never the match.
# A transcript is what an agent saw and printed, and an artifact of a public repository is public: GitHub masks secrets in logs, not in files.
# Usage: dogfood-scrub.sh <folder> [file whose whole content is a secret]... ; the values of SCRUB_SECRETS (names, space separated) count too.
set -uo pipefail
dir="${1:?folder}"
shift
bad=0
check() { # check <kind> <grep -E pattern>
  local files
  files="$(grep -rlE -e "$2" "$dir" 2>/dev/null || true)"
  if [ -n "$files" ]; then
    printf '%s\n' "$files" | while IFS= read -r f; do echo "::error title=Credential in a kept file::$f looks like it holds $1"; done
    return 1
  fi
}
check "a JSON web token" 'eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]*' || bad=1
check "an Anthropic key" 'sk-ant-[A-Za-z0-9_-]{8,}' || bad=1
check "a GitHub token" '(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}' || bad=1
check "an authorization header" '[Aa]uthorization["'"'"': =]+[Bb]earer +[A-Za-z0-9._-]{16,}' || bad=1

# Exact values: the token files and the secrets of the job, matched as fixed strings.
values="$(mktemp)"
trap 'rm -f "$values"' EXIT
for file in "$@"; do
  if [ -s "$file" ]; then cat "$file" >> "$values"; printf '\n' >> "$values"; fi
done
for name in ${SCRUB_SECRETS:-}; do
  value="${!name:-}"
  if [ -n "$value" ]; then printf '%s\n' "$value" >> "$values"; fi
done
if [ -s "$values" ]; then
  files="$(grep -rlF -f "$values" "$dir" 2>/dev/null || true)"
  if [ -n "$files" ]; then
    printf '%s\n' "$files" | while IFS= read -r f; do echo "::error title=Credential in a kept file::$f holds the value of a secret of this job"; done
    bad=1
  fi
fi
exit "$bad"
