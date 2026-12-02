# Decisions

Non-obvious choices, newest last. Each says what was chosen, and why when the why is not obvious.

## Fixed at the start

- Name `Nullean.Silk`, CLI command `silk`, MIT. .NET 11, libraries also net10.0.
- **Generalize, do not redesign.** The starting point is `src/McpElastic.Agentic` in `elastic/mcp-elastic-co-tests`
  (a Claude Code runner, a stream-json parser, a `claude -p` judge, `mustCall`/`mustNotCall` checks). Behaviour is
  ported first, unchanged; the judge, trials and other agents are separate changes on top.
- **Two ways to reach an agent, behind one seam.** A native runner per CLI (its headless JSON output carries usage, cost
  and skill signals that ACP does not guarantee) and one generic ACP runner for agents that speak the Agent Client
  Protocol. Both produce the same normalized transcript, so checks, judging and reports do not know which was used.
- **judy code is copied, not referenced.** The chat backends, judge cache and the paired randomization test are ported
  from nullean/judy into silk, so an eval harness does not depend on a search-relevance library. A shared package
  extracted from both is a possible later change.
- **Build scripts are mise tasks in bash, not Runna.Fs.** The first handoff named Runna.Fs; judy and snapshots, which
  silk is meant to match, run the same task names as bash mise tasks. Revisit if a task needs real typed logic.
- **Live runs are separate.** They spend API calls and need real CLIs, so they are `mise run live` (the credential-free
  `examples/hello` suite), run by hand, and never in CI. `mise run test` skips any `*.Live.Tests` project should one appear.
- **Scaffold ships only the core and the CLI.** The agents and ACP projects are added in the changes that give them
  content, not as empty packages.

## The prototype port (milestone 2)

- **Ported unchanged in behaviour:** the `claude -p` flags, the stream-json parsing, the judge prompt and `{verdict,
  reasons}` answer, structural checks, and the report. Each ported file names its origin in a comment.
- **Deliberate differences from the prototype:**
  - The judge prompt says "one or more MCP servers" instead of "Elastic Cloud".
  - A tool is `server/tool`, split from `mcp__server__tool` by position, not by a configured server name. The prototype's
    prefix had to match `McpConfig.ServerName` and a mismatch silently un-matched every check; there is nothing to
    mismatch now.
  - An MCP server the init event reports as not connected fails the trial. Verified live: with a server whose command does
    not exist, Claude Code still exits 0 with `is_error: false`, so without this a broken server would pass silently.
  - `max_turns` is a check, and fails when the agent does not report its turns rather than passing unchecked.
  - Scenarios are YAML in a suite file, not one JSON file each, and setup is shell hooks instead of hardcoded Elasticsearch
    calls, so nothing in silk knows about any particular server.
- **The agent is not config-isolated yet.** Only MCP servers are (`--strict-mcp-config`). A scratch `CLAUDE_CONFIG_DIR`
  would also drop the user's skills and `CLAUDE.md`, but it also drops the login, so it needs an auth hand-over that has
  not been verified. Until then a run can be influenced by the user's own Claude Code setup; skill evals must not rely on
  this.
- **Windows hooks run from a `.cmd` file.** `cmd /c <command>` breaks on any command containing a quote, because .NET
  escapes it as `\"`. Found by CI on windows-latest, not locally; the fix is untested outside CI.
- **Hooks print `KEY=VALUE`** to hand values to the prompt. It is the smallest mechanism that replaces the prototype's
  per-run index name, and it needs no templating language.
- **Exit 3 means the run itself failed** (could not start, timed out, no result message), kept apart from exit 1 (a
  scenario genuinely failed) so CI can tell broken infrastructure from a regression.
- **`ToolSearch` shows up as a tool call.** Claude Code loads MCP tools on demand through its own `ToolSearch` tool, so a
  transcript has it ahead of the first MCP call. It is a built-in tool with no server; `called:` and `not_called:` ignore it
  unless named.
- **Mutation results.** Every behaviour below was broken on purpose and the suite failed: required/forbidden/turn/MCP-error
  checks, the checks-override-the-judge rule, verdict parsing, MCP-prefix splitting, result and error-flag attachment, usage,
  init-event MCP failures, env-reference resolution, teardown, placeholder checks, relative stdio commands, the credentials
  file's mode and deletion, stdin closing, timeout kill, `--max-turns` and `--strict-mcp-config` being passed, and the
  exit code for a failed run. A first run was contaminated: a restored file kept its old timestamp, so MSBuild reused a
  mutated DLL. Always `touch` a restored file.
- **Not ported:** the six Elastic scenarios. They depend on the prototype repo's token helper and index setup, which
  silk should not guess at.
