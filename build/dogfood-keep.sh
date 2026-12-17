#!/usr/bin/env bash
# What dogfood.yml uploads from a run folder, as two small folders instead of the whole thing. The run folder holds the agent's raw
# output and every tool result: all of it is public in a public repository's artifacts, so only what is needed leaves the job.
#   KEEP/report   report.md, results.json, axes.json (which way each axis moved: the pull request comment reads it) and the JUnit file.
#   KEEP/baseline results.json and, per trial, the tool calls (name, server, input; no result) and the usage: all that
#                 `silk run --baseline` reads from a baseline. No raw output, no final answer, no tool result.
# Usage: dogfood-keep.sh <run folder> <junit file> <keep folder>
set -euo pipefail
run="${1:?run folder}"
junit="${2:?junit file}"
keep="${3:?keep folder}"

rm -rf "$keep"
mkdir -p "$keep/report" "$keep/baseline"
[ -d "$run" ] || exit 0

for f in report.md results.json axes.json; do
  if [ -f "$run/$f" ]; then cp "$run/$f" "$keep/report/$f"; fi
done
if [ -f "$junit" ]; then cp "$junit" "$keep/report/results.xml"; fi

# A suite with arms has a folder per arm: keep the layout.
(cd "$run" && find . -name results.json -o -name '*.trial.json') | while IFS= read -r rel; do
  mkdir -p "$keep/baseline/$(dirname "$rel")"
  case "$rel" in
    *.trial.json)
      jq '{transcript: {toolCalls: [(.transcript.toolCalls // [])[] | del(.result)], usage: .transcript.usage}}' "$run/$rel" > "$keep/baseline/$rel"
      ;;
    *) cp "$run/$rel" "$keep/baseline/$rel" ;;
  esac
done
