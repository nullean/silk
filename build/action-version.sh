#!/usr/bin/env bash
# Which silk version the GitHub Action installs. Prints it, or nothing for "the latest release".
#   build/action-version.sh <version input> <action ref>
# An explicit version input wins. Otherwise a ref that is an exact release (0.1.0, 0.1.0-alpha.1) installs that same version, so
# `uses: nullean/silk@0.1.0` runs silk 0.1.0 and not whatever is newest; a floating ref (v0.1, a branch, a SHA) installs the latest.
# Runs on bash 3.2 (macOS) and Git Bash (Windows).
set -euo pipefail
input="${1:-}"
ref="${2:-}"
if [ -n "$input" ]; then
  printf '%s\n' "$input"
elif printf '%s' "$ref" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$'; then
  printf '%s\n' "$ref"
fi
