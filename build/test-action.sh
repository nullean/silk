#!/usr/bin/env bash
# Offline tests for the GitHub Action's scripts (build/action-version.sh and build/action-run.sh), with a fake silk: no agent, no network.
# Runs on bash 3.2 (macOS) and Git Bash (Windows).
set -uo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0
pass() { printf 'ok   %s\n' "$1"; }
fail() { printf 'FAIL %s\n' "$1"; failures=$((failures + 1)); }
expect() { # expect <name> <expected> <actual>
  if [ "$2" = "$3" ]; then pass "$1"; else fail "$1: expected [$2] got [$3]"; fi
}

# ---- action-version.sh
version() { "$root/build/action-version.sh" "$@"; }
expect "input wins over the ref" "2.0.0" "$(version 2.0.0 0.1.0)"
expect "an exact release ref installs that version" "0.1.0" "$(version '' 0.1.0)"
expect "a prerelease ref installs that version" "0.2.0-alpha.1" "$(version '' 0.2.0-alpha.1)"
expect "a floating minor ref installs the latest" "" "$(version '' v0.1)"
expect "a branch ref installs the latest" "" "$(version '' main)"
expect "a full SHA ref installs the latest" "" "$(version '' 5a403ad0a40802f04f6cf05d4260b3737f83260e)"
expect "an incomplete version ref installs the latest" "" "$(version '' 0.1)"
expect "a ref carrying a command is not a version" "" "$(version '' '0.1.0; echo pwned')"
expect "no input and no ref installs the latest" "" "$(version '' '')"

# ---- action-run.sh, against a fake silk that records its arguments and exits with FAKE_EXIT
fake="$work/silk"
cat > "$fake" <<'FAKE'
#!/usr/bin/env bash
printf '%s\n' "$@" > "$FAKE_ARGS"
exit "${FAKE_EXIT:-0}"
FAKE
chmod +x "$fake"
export FAKE_ARGS="$work/args"

run() { # run <exit code of fake silk> ; the rest of the environment is the caller's
  FAKE_EXIT="$1" SILK="$fake" GITHUB_OUTPUT="$work/out" "$root/build/action-run.sh"
}
reset() { : > "$work/out"; rm -f "$FAKE_ARGS"; unset SUITE AGENT TRIALS ARM SCENARIO JUDGE MAX_COST_USD EXTRA_ARGS JUNIT OUTPUT PR_ARTIFACT PR_ARTIFACT_NAME BASELINE; }

reset; export SUITE=s.silk.yaml JUNIT=j.xml OUTPUT=run
run 0; code=$?
expect "the script itself exits 0 whatever silk did (the action fails the job later)" "0" "$code"
expect "minimal arguments, in order" "run s.silk.yaml --agent claude --junit j.xml --output run" "$(tr '\n' ' ' < "$FAKE_ARGS" | sed 's/ $//')"
expect "outputs name the exit code, the junit file and the run folder" "exit-code=0 junit=j.xml run-directory=run" "$(tr '\n' ' ' < "$work/out" | sed 's/ $//')"

reset; export SUITE=s.silk.yaml JUNIT=j.xml OUTPUT=run AGENT=codex TRIALS=3 ARM=with SCENARIO=one JUDGE=anthropic MAX_COST_USD=5 EXTRA_ARGS='--judge-model m --judge-cache c'
run 1; code=$?
expect "a failing silk does not fail the script" "0" "$code"
expect "every option is passed, extra arguments split on spaces into separate arguments" \
  "run|s.silk.yaml|--agent|codex|--junit|j.xml|--output|run|--trials|3|--arm|with|--scenario|one|--judge|anthropic|--max-cost-usd|5|--judge-model|m|--judge-cache|c" \
  "$(tr '\n' '|' < "$FAKE_ARGS" | sed 's/|$//')"
expect "the exit code of silk is reported" "exit-code=1" "$(head -1 "$work/out")"

reset; export SUITE=s.silk.yaml JUNIT=j.xml OUTPUT=run PR_ARTIFACT=true PR_ARTIFACT_NAME='leg 1'
run 0
expect "pr-artifact passes the flag and the name as one argument" "run|s.silk.yaml|--agent|claude|--junit|j.xml|--output|run|--pr-artifact|--pr-artifact-name|leg 1" \
  "$(tr '\n' '|' < "$FAKE_ARGS" | sed 's/|$//')"

reset; export SUITE=s.silk.yaml JUNIT=j.xml OUTPUT=run PR_ARTIFACT=true BASELINE='old run'
run 0
expect "a baseline is one argument after the pr-artifact flags" "run|s.silk.yaml|--agent|claude|--junit|j.xml|--output|run|--pr-artifact|--pr-artifact-name|silk|--baseline|old run" \
  "$(tr '\n' '|' < "$FAKE_ARGS" | sed 's/|$//')"

reset; export SUITE=s.silk.yaml JUNIT=j.xml OUTPUT=run PR_ARTIFACT=false BASELINE=old
run 0
expect "pr-artifact false passes no flag, and no baseline either" "run s.silk.yaml --agent claude --junit j.xml --output run" "$(tr '\n' ' ' < "$FAKE_ARGS" | sed 's/ $//')"

reset; export SUITE=s.silk.yaml JUNIT=j.xml OUTPUT=run
run 3 >/dev/null
expect "exit code 3 is reported" "exit-code=3" "$(head -1 "$work/out")"

reset; export SUITE='a suite with spaces.silk.yaml' JUNIT=j.xml OUTPUT=run
run 0
expect "a suite path with spaces stays one argument" "a suite with spaces.silk.yaml" "$(sed -n 2p "$FAKE_ARGS")"

reset; export SUITE='$(echo pwned).silk.yaml' JUNIT=j.xml OUTPUT=run
run 0
expect "a suite path is never executed" '$(echo pwned).silk.yaml' "$(sed -n 2p "$FAKE_ARGS")"

reset; export JUNIT=j.xml OUTPUT=run
if run 0 >/dev/null 2>&1; then fail "a missing suite is refused"; else pass "a missing suite is refused"; fi

if [ "$failures" -ne 0 ]; then echo "$failures failure(s)"; exit 1; fi
echo "all action script tests passed"
