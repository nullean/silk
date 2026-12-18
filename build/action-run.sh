#!/usr/bin/env bash
# What the GitHub Action runs: `silk run` with JUnit output, then report the exit code as a step output instead of failing, so the
# action can upload the results before it fails the job. Inputs arrive as environment variables, never interpolated into a command.
# Runs on bash 3.2 (macOS) and Git Bash (Windows).
set -euo pipefail
: "${SUITE:?SUITE is required}"
: "${JUNIT:?JUNIT is required}"
: "${OUTPUT:?OUTPUT is required}"
silk="${SILK:-silk}"

args=(run "$SUITE" --agent "${AGENT:-claude}" --junit "$JUNIT" --output "$OUTPUT")
if [ -n "${TRIALS:-}" ]; then args+=(--trials "$TRIALS"); fi
if [ -n "${ARM:-}" ]; then args+=(--arm "$ARM"); fi
if [ -n "${SCENARIO:-}" ]; then args+=(--scenario "$SCENARIO"); fi
if [ -n "${JUDGE:-}" ]; then args+=(--judge "$JUDGE"); fi
if [ -n "${MAX_COST_USD:-}" ]; then args+=(--max-cost-usd "$MAX_COST_USD"); fi
if [ "${PR_ARTIFACT:-false}" = "true" ]; then args+=(--pr-artifact --pr-artifact-name "${PR_ARTIFACT_NAME:-silk}"); if [ -n "${BASELINE:-}" ]; then args+=(--baseline "$BASELINE"); fi; fi
if [ -n "${EXTRA_ARGS:-}" ]; then
  read -r -a extra <<< "$EXTRA_ARGS"
  args+=("${extra[@]}")
fi

set +e
"$silk" "${args[@]}"
code=$?
set -e

{
  echo "exit-code=$code"
  echo "junit=$JUNIT"
  echo "run-directory=$OUTPUT"
} >> "${GITHUB_OUTPUT:-/dev/null}"
exit 0
