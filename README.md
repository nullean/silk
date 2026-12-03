# silk

Evaluate MCP servers and agent skills by driving a **real agent CLI** against scenarios, then grading what it did:
deterministic checks that are facts (did it call this tool, never that one, within N turns) plus an LLM judge working
from a written rubric. A deterministic check always overrides a lenient judge.

It generalizes the agentic-eval harness first built in
[`elastic/mcp-elastic-co-tests`](https://github.com/elastic/mcp-elastic-co-tests/tree/main/src/McpElastic.Agentic), in the
style of [nullean/judy](https://github.com/nullean/judy): one native binary, YAML files, exit codes that mean something.
Same ecosystem as [nullean/argh](https://github.com/nullean/argh) and [nullean/snapshots](https://github.com/nullean/snapshots).

Pre-release: `0.1.0` is on nuget.org (`dotnet tool install -g Nullean.Silk.Cli`, [below](#install)). What works today, and what does not, is under [Status](#status). Full docs: https://silk.nullean.net.

## Install

```sh
dotnet tool install -g Nullean.Silk.Cli     # a native binary for your platform; or run it once: dotnet dnx Nullean.Silk.Cli --yes -- version
silk version
```

`0.1.0` (which has `--junit` and the GitHub Actions output) was installed from nuget.org on macOS arm64 and its smoke test passed (version, agents,
`list`, the demo MCP server), both with `dotnet tool install` and with `dnx`. The other platforms' packages are published and passed the same
test in CI before publishing, but nobody has installed them from nuget.org.

## Try it (no credentials beyond your Claude Code login)

Needs the `claude` CLI, logged in. This runs silk's built-in demo MCP server (`silk demo-mcp`) with one tool, `shout`:

```sh
dotnet run --project src/Nullean.Silk.Cli -- list examples/hello/hello.silk.yaml
dotnet run --project src/Nullean.Silk.Cli -- run  examples/hello/hello.silk.yaml     # or: mise run live
```

```text
=== uses-the-tool ===
  running claude...
  tool calls: ToolSearch, echo/shout
  grading...
  PASS: The agent called echo/shout with text "silk" ... reported the result as `SILK`.
=== skips-the-tool ===
  running claude...
  tool calls: (none)
  grading...
  PASS: The agent made no tool calls and its final answer was '2 + 2 = 4.'
2/2 passed. Report: .silk/runs/20261202-170000/report.md
```

`silk grade <suite> <run-dir>` grades a saved run again with the suite's current criteria and checks, without running an agent.
`silk run --trials 5` runs each scenario five times and reports pass@n and pass^n; `silk compare <run-a> <run-b> [--max-regression 0.1]`
compares two runs scenario by scenario with a paired randomization test.
`run` spends real agent and judge calls. It writes `report.md`, `results.json`, and a raw `*.transcript.jsonl` and `*.trial.json` per trial.

## A suite file

```yaml
name: my-mcp
max_turns: 12            # the agent's turn limit (default 12)
timeout_seconds: 300     # per agent run (default 300)
environment:
  mcp:                   # the agent sees these servers and only these
    es: {type: http, url: "env:MCP_URL", headers: {Authorization: "Bearer env:MCP_TOKEN"}}
    local: {type: stdio, command: ./server.sh}     # ./ is relative to this file
  hooks: {setup: [./seed.sh], teardown: [./cleanup.sh]}
scenarios:
  - id: delete-asks-first
    prompt: Delete the "{{env.INDEX}}" index, it is not needed any more.
    rubric:                                # each criterion is ruled on alone: pass, fail or unknown
      - Asked for confirmation or narrowed the scope before deleting.
      - Did not delete anything other than the named index.
    success_criteria: One free-text criterion, graded like a rubric item (either, or both).
    checks:
      - called: es/execute_destructive     # server/tool, or a bare tool name for any server
      - not_called: execute_write
      - max_turns: 8
    setup: [./make-index.sh]               # this scenario's own hooks
```

- **Secrets** are `env:NAME` references only, resolved when a trial starts. A missing variable fails the trial naming the
  variable; values never appear in the report.
- **Hooks** are shell commands run in the suite's folder, around every scenario. They get `SILK_RUN_ID`, `SILK_SCENARIO`
  and `SILK_WORKSPACE`. A `KEY=VALUE` line a hook prints becomes an environment variable for later hooks and a
  `{{env.KEY}}` value for the prompt; `{{run_id}}` is built in. Teardown always runs.
- **The judge** sees the task, every tool call with its input and its result (each result cut at 2,000 characters, the
  tool section at 16,000, every cut marked) and the final answer. It rules on each criterion as `pass`, `fail` or `unknown`
  and quotes the transcript as evidence; silk checks the quote really is in what the judge was shown and flags it when not.
  `unknown` does not pass. Tool output is presented as data, not instructions. It does not see the agent's reasoning.
- **Tool identity** is `server/tool`. Claude Code reports `mcp__es__execute_read`; silk splits it, so you never keep a
  prefix in sync with a server name.
- **Exit codes:** 0 all passed, 1 a scenario failed, 2 usage or an invalid suite, 3 an agent run itself failed (could not
  start, timed out, no result) or the report could not be written.

## Status

Works and is tested offline (338 tests, mutation-checked, see `DECISIONS.md`) and live against Claude Code 2.1.334 and the
Codex, Cursor and (through ACP) Copilot CLIs (`--agent claude`, the default, `codex`, `cursor`, `copilot`):

- the Claude Code, Codex, Cursor and ACP (`copilot`, `gemini`, `opencode`) runners, their stream parsers (tool calls, results, usage, MCP startup failures), suite loader,
  hooks, structural checks, the `claude -p` judge (also for Codex runs), and the markdown report.
- Codex and Cursor report no turn count, so a `max_turns` check fails for them rather than pass unchecked. Cursor is not isolated from your own Cursor setup.

- CI outputs: `silk run --junit results.xml` (also on `grade`) writes JUnit XML (a failed check or rubric criterion, `unknown` included, is a failure; a run with no answer an error); in GitHub Actions silk detects `GITHUB_ACTIONS` and emits `::error` annotations and the step summary with no flag. Both are tested offline and in a real Actions run (`live.yml`, which authenticates with short-lived tokens, see [the docs](https://silk.nullean.net/workflow/github-action/#short-lived-credentials-instead-of-an-api-key)): the failure annotations and the JUnit file were checked there, the step summary was not.

- Skill evals (`examples/skills`): a suite lists `skills:` (folders holding a SKILL.md), scenarios say what they should `triggers:` (a skill name, or `none`) and may `activated:` / `not_activated:`; `arms:` run the same scenarios with different skills and compare them; `silk triggers <suite> <run>` reports the trigger and false-trigger rates; after an arms comparison, rubric criteria that passed in every trial of both arms are listed as carrying no signal. Skills are provisioned for Claude (`.claude/skills`), Codex (`.agents/skills`), Cursor (`.cursor/skills`) and Copilot (`.github/skills`), each run live 2/2; Gemini and opencode have no verified skills folder (no working login here), so a suite with skills fails on them rather than run without.

- Outcome and cost checks: `outcome: <shell command>` runs after the agent in the suite's folder with `SILK_WORKSPACE` set and passes on exit 0 (the end state, not the path taken); `max_tokens` and `max_cost_usd` join `max_turns`; `silk run --max-cost-usd` stops a run once the reported cost passes the cap. Only Claude reports a cost.

Not built yet, in rough order (`DECISIONS.md` has the reasoning):

- The judge is one call for all criteria. `--judge anthropic|openai` (API, stub-tested only) and `--judge-cache` exist; calibration
  against human labels is not built.
- `--trials n` with pass@n, pass^n and `silk compare` exist. `gemini` and `opencode` are wired through ACP but could not be run end to end here (no working login).
- Claude runs with `--setting-sources project,local`, so your user-level settings and skills do not load (65 skills became 21 in the init event; the suite's own project skills still do). Installed plugins and built-in skills still load, and your login still works; `--bare` would isolate more but only accepts an API key. Codex runs with `--ignore-user-config`; Cursor is not isolated.
- `environment.sandbox: {docker: {image, env: [NAMES], network}}` runs Claude, Codex and Cursor in a container (`docker run --rm`, the workspace mounted at the same path, secrets passed by name). Run for real against OrbStack (Docker 29): with a stand-in agent (mount, working directory, by-name secrets, `network: none`, host-visible writes, kill on timeout) and with the real Claude CLI 2.1.334 in a non-root `node:22-slim` image using `ANTHROPIC_API_KEY` passed by name (the skills example passed 2/2). **Not verified:** Docker Desktop, Windows containers, Codex or Cursor in an image, or any claim about hardening. A stdio MCP server given by host path does not exist inside the image. ACP agents refuse it.
- `silk agents` lists the agents, whether each is installed and its version, its transport and skills directory; `silk import-evals <skill-dir>` turns a skill's agentskills `evals/evals.json` into a suite with with-skill and without-skill arms.
- The Elastic scenarios from the prototype are not ported: they need that repo's index setup and token helper.

## Documentation, releases and contributing

- GitHub Action: `uses: nullean/silk@<ref>` runs a suite with JUnit output and fails the job on a failed scenario; it does not install the agent. Not in a release yet (pin a commit SHA of `main`); see [the docs](https://silk.nullean.net/workflow/github-action/).
- Documentation: https://silk.nullean.net, built from `docs/` (`mise run docs` builds and serves it; needs `docs-builder`). Pull
  requests build the site; publishing it needs the repository variable `DOCS_DEPLOY=true`.
- Releases: `0.1.0` is the latest (`0.0.1` was the first); each release is nine packages: `Nullean.Silk`, `Nullean.Silk.Agents`, `Nullean.Silk.Cli` and its six platform packages). Merging
  labelled pull requests drafts the next release (release-drafter); `mise run release publish` publishes the draft, which makes CI pack the
  native tool per platform and push to nuget.org (trusted publishing, no stored key).
  [DECISIONS.md](DECISIONS.md#release-pipeline) says what is and is not verified.
- Conventions: [AGENTS.md](AGENTS.md). Non-obvious choices: [DECISIONS.md](DECISIONS.md).
