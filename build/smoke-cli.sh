#!/usr/bin/env bash
# Smoke-tests an installed silk: starts, lists its agents, serves its demo MCP server and reads a suite, with no agent
# CLI, no credential and no network.
# Usage: build/smoke-cli.sh <command that runs silk>...
#   build/smoke-cli.sh ./tool/silk
#   build/smoke-cli.sh dotnet dnx Nullean.Silk.Cli@1.2.3 --add-source ./feed --yes
# Runs on bash 3.2 (macOS) and Git Bash (Windows).
set -euo pipefail

if [ "$#" -eq 0 ]; then
  echo "usage: $0 <command that runs silk>..." >&2
  exit 2
fi

root="$(cd "$(dirname "$0")/.." && pwd)"
fail() { echo "SMOKE FAILED: $*" >&2; exit 1; }

# Runs silk with the given arguments; sets $out and $code.
run() {
  set +e
  out="$("$@" 2>&1)"
  code=$?
  set -e
  printf '$ %s\n%s\n[exit %s]\n' "$*" "$out" "$code"
}

run "$@" --version
[ "$code" -eq 0 ] || fail "--version should exit 0"

run "$@" agents
[ "$code" -eq 0 ] || fail "agents should exit 0 whether or not any agent is installed"
case "$out" in *claude*) ;; *) fail "agents should list claude" ;; esac

run "$@" list "$root/examples/hello/hello.silk.yaml"
[ "$code" -eq 0 ] || fail "list should exit 0"
case "$out" in *uses-the-tool*) ;; *) fail "list should show the hello scenarios" ;; esac

# The demo MCP server answers a tool call over stdio.
set +e
out="$(printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"shout","arguments":{"text":"smoke"}}}' | "$@" demo-mcp 2>&1)"
code=$?
set -e
printf '$ %s demo-mcp (scripted)\n%s\n[exit %s]\n' "$*" "$out" "$code"
[ "$code" -eq 0 ] || fail "demo-mcp should exit 0 when its input ends"
case "$out" in *SMOKE*) ;; *) fail "demo-mcp should upper-case the text" ;; esac

echo "smoke ok"
