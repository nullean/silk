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

# ---- dogfood-keep.sh and dogfood-scrub.sh: what a run uploads, and the check that nothing secret goes with it
run_dir="$work/run"
mkdir -p "$run_dir/arm"
printf '{"suite":"s","agent":"claude","scenarios":[]}' > "$run_dir/results.json"
printf '# report\n' > "$run_dir/report.md"
printf '{"suite":"s","agent":"claude","axes":[]}' > "$run_dir/axes.json"
printf '<testsuites/>' > "$work/j.xml"
secret_jwt='eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4eHh4eHh4eHgifQ.c2lnbmF0dXJlc2lnbmF0dXJl'
cat > "$run_dir/one.trial.json" <<JSON
{"scenario":"one","prompt":"p","transcript":{"rawOutput":"RAW $secret_jwt","finalAnswer":"FINAL","toolCalls":[{"id":"1","server":"echo","name":"shout","input":{"t":"x"},"result":"RESULT-SECRET"}],"usage":{"costUsd":0.5}},"outcomeViolations":[]}
JSON
cp "$run_dir/one.trial.json" "$run_dir/arm/two.trial.json"
cp "$run_dir/results.json" "$run_dir/arm/results.json"; printf "# arm\\n" > "$run_dir/arm/report.md"
keep="$work/keep"
"$root/build/dogfood-keep.sh" "$run_dir" "$work/j.xml" "$keep"
expect "the report folder holds the reports, results and axes of every arm and the JUnit file" "arm/report.md arm/results.json axes.json report.md results.json results.xml" \
  "$(cd "$keep/report" && find . -type f | sed 's|^\./||' | sort | tr '\n' ' ' | sed 's/ $//')"
expect "the received folder keeps the arms layout" "arm/results.json arm/two.trial.json one.trial.json results.json" \
  "$(cd "$keep/received" && find . -type f | sed 's|^\./||' | sort | tr '\n' ' ' | sed 's/ $//')"
expect "a received trial has the tool call without its result, and the usage" '{"transcript":{"toolCalls":[{"id":"1","server":"echo","name":"shout","input":{"t":"x"}}],"usage":{"costUsd":0.5}}}' \
  "$(jq -c . "$keep/received/one.trial.json")"
if grep -rqE 'RAW|FINAL|RESULT-SECRET|eyJ' "$keep"; then fail "nothing from the raw output, the answer or a result is kept"; else pass "nothing from the raw output, the answer or a result is kept"; fi
if "$root/build/dogfood-scrub.sh" "$keep" >/dev/null 2>&1; then pass "a clean folder passes the scrub"; else fail "a clean folder passes the scrub"; fi

scrub_dir="$work/scrub"
for case in "a JSON web token|$secret_jwt" "an Anthropic key|sk-ant-api03-abcdefgh12345678" "a GitHub token|ghs_abcdefghijklmnopqrstuvwxyz0123456789" "a bearer header|Authorization: Bearer abcdefghijklmnop1234"; do
  rm -rf "$scrub_dir"; mkdir -p "$scrub_dir"
  printf 'text %s more\n' "${case#*|}" > "$scrub_dir/f.txt"
  if "$root/build/dogfood-scrub.sh" "$scrub_dir" >/dev/null 2>&1; then fail "the scrub stops ${case%%|*}"; else pass "the scrub stops ${case%%|*}"; fi
done
rm -rf "$scrub_dir"; mkdir -p "$scrub_dir"
printf 'plain-secret-value-123' > "$work/tokenfile"
printf 'x plain-secret-value-123 y' > "$scrub_dir/f.txt"
if "$root/build/dogfood-scrub.sh" "$scrub_dir" "$work/tokenfile" >/dev/null 2>&1; then fail "the scrub stops the content of a token file"; else pass "the scrub stops the content of a token file"; fi
if MY_SECRET=plain-secret-value-123 SCRUB_SECRETS="MY_SECRET" "$root/build/dogfood-scrub.sh" "$scrub_dir" >/dev/null 2>&1; then fail "the scrub stops the value of a named secret"; else pass "the scrub stops the value of a named secret"; fi
out="$(MY_SECRET=plain-secret-value-123 SCRUB_SECRETS="MY_SECRET" "$root/build/dogfood-scrub.sh" "$scrub_dir" "$work/tokenfile" 2>&1)"
if printf '%s' "$out" | grep -q 'plain-secret-value-123'; then fail "the scrub never prints the secret"; else pass "the scrub never prints the secret"; fi
rm -rf "$scrub_dir"; mkdir -p "$scrub_dir"; printf 'nothing here' > "$scrub_dir/f.txt"
if SCRUB_SECRETS="UNSET_NAME" "$root/build/dogfood-scrub.sh" "$scrub_dir" "$work/missing" >/dev/null 2>&1; then pass "an unset secret and a missing file are not matches"; else fail "an unset secret and a missing file are not matches"; fi

if [ "$failures" -ne 0 ]; then echo "$failures failure(s)"; exit 1; fi
echo "all action script tests passed"
