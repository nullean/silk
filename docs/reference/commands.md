# Commands

`silk <command> --help` prints the same text.

## run

```text
silk run <suite> [options]
```

Run a suite against a real agent CLI, grade each scenario with an LLM judge and the suite's deterministic checks, and write
`report.md` and the raw transcripts. Spends real agent and judge calls.

| Option | Meaning |
|---|---|
| `--agent <name>` | `claude` (default), `codex`, `cursor`, `copilot`, `gemini` or `opencode` |
| `--scenario <id>` | run only this scenario (and every wording of it, when it has `variants:`) |
| `--split <names>` | run only the scenarios in these splits (`train`, `validation`, `holdout`; comma-separated). Without it everything but the holdout runs |
| `--output <folder>` | where to write the run; default `.silk/runs/{timestamp}` |
| `--judge cli\|anthropic\|openai` | the judge backend; default `cli` (a `claude -p` call) |
| `--judge-model <name>` | the model for an API judge |
| `--judge-cache <folder>` | remember verdicts |
| `--trials <n>` | run each scenario n times; reports pass@n and pass^n |
| `--arm <name>` | run only this arm; without it every arm runs and each is compared with the baseline arm |
| `--baseline-arm <name>` | the arm the others are compared with, overriding the suite's `baseline:` (default: the first arm) |
| `--max-cost-usd <n>` | stop once the reported cost passes n; exit 1 |
| `--agent-model <model>` | the model the agent under test uses, overriding the suite's `model:`. Supported for `claude`, `codex` and `cursor`; any other agent fails the trial instead of running a different model |
| `--junit <file>` | (0.1.0 and later) also write the results as JUnit XML; see [In CI](../workflow/ci.md#reports-for-ci-systems) |
| `--pr-artifact`, `--pr-artifact-name <name>`, `--baseline <folder>` | also publish what failed and what got better or worse to the pull request as an HTML pull request artifact (default name `silk`), compared with the earlier run folder `--baseline`; nothing is published when nothing changed and nothing failed. Also writes `axes.json` beside the run, which `silk pr-comment` reads. Needs `GITHUB_TOKEN` and `pull-requests: write`, and only warns when it cannot; see [the action](../workflow/github-action.md#what-changed-on-the-pull-request) |

## grade

`silk grade <suite> <run-directory>`: grade a saved run again with the suite's current criteria, checks and judge, without running
an agent. Writes `report.regrade.md` and leaves the original report alone. Takes `--scenario`, `--output`, `--judge`,
`--judge-model`, `--judge-cache` (default `.silk/judge-cache`), `--junit <file>` and `--pr-artifact` (with `--pr-artifact-name` and `--baseline`).

## compare

`silk compare <baseline> <candidate>... [--max-regression <0..1>]`: compare each candidate run folder (or its `results.json`) with
the baseline scenario by scenario on pass rate, with a paired randomization test; several candidates also get one table. Exits 1 when
`--max-regression` is given and any candidate's mean pass rate fell by more than that.

## trend

`silk trend <run>...`: pass rate and cost over stored runs, oldest first, with the change from one run to the next. A run is a run
folder (one holding a `results.json`), a folder of run folders such as `.silk/runs`, or a glob of them (`'.silk/runs/2026-*'`, quoted
so the shell leaves it to silk). Folders found by a glob or inside a folder are in name order, which is time order for the timestamped
folders `silk run` writes; arguments keep the order given. Cost is the sum of the trials that reported one; a figure silk estimated is
marked, and a run in which only some trials were priced says how many. Runs no agent.

## status and accept

`silk status <suite>... [--run <folder>] [--facts] [--freshness <freshness.json>] [--judge cli|anthropic|openai]` says which scenarios of a run differ from the **accepted baseline** kept beside each suite
(`.baseline` in a suite folder, `name.silk.baseline` beside a suite file): `changed` (a pass rate, a skill's trigger or false-trigger rate, or a reliability moved by half or more: one trial of three flipping is
noise; cost is not compared; with the rows), `new` (no baseline yet) and `orphan` (a baseline for a scenario the suite no longer has). It exits 1 while any
is pending and runs no agent. `--run` is a run folder (or a folder with one sub-folder per suite name); without it the newest run under
`.silk/runs` is used.

`silk accept <suite>... [<scenario>...] [--all] [--run <folder>]` writes the pending scenarios of the run as the baseline, to be committed
with the change that moved them. A scenario is named by its key (`handling/shouts-once`, with an arm `uplift/with-skill/pineapple`), by any
suffix from a `/` (`shouts-once`), or by a quoted glob (`'handling/*'`, `'**'`); quote it so the shell leaves it alone. `--all` accepts
everything pending. A scenario that is not pending is never rewritten, and a pattern that matches nothing pending is an error. An orphan
is deleted. A baseline holds, per trial, whether it passed, the skills loaded and the usage, never a transcript. `--baseline <folder>` on
`run` and `grade` takes an accepted baseline as readily as a run folder.

With `--facts` (on by itself once the baseline has `facts/`), `status` also starts each server of the suite for its tool list and reads
each skill folder, compares them with the accepted [facts](../evaluate/durability/drift.md), and needs no run: a changed tool
description fails with no agent involved. Changes wait in `*.received.json` beside the accepted file. `accept` takes facts by the key
`facts/<kind>/<subject>` (for example `surface/docs`) or with `--all`.

## triggers

`silk triggers <suite> <run-directory>`: from a saved run, show which skill each scenario activated against the skill it should
trigger, with the trigger rate and the false-trigger rate. Exits 1 on a miss or a false trigger. Runs no agent.
When the suite gives the agent more than one skill, it adds a **who took each prompt** block: for each skill, how many of its
prompts it got (and the rate), which skill took the rest (or that none loaded), and how many prompts it loaded for that were meant for another skill or
for `none`.
Given the run folder of a suite with arms or a [`bundle:`](../concepts/skills.md), it reports each arm and then a **by bundle** table:
the arm, how many skills it held, the trigger rate, the false-trigger rate, and an estimate of the size of the skills' names and
descriptions (four characters a token, not a measurement of any agent). It exits 1 if any arm misses or falsely triggers.

## draft

`silk draft <skill> [--output <file>] [--tasks 4] [--negatives 2] [--judge cli|anthropic|openai] [--judge-model <name>]`: a model reads
the skill's `SKILL.md` (and the names of its other files) and proposes **task** scenarios, each with a rubric and `triggers: <skill>`,
and **negative** scenarios with `triggers: none`: near-miss requests the skill must not load for. silk writes the suite file itself
(default `tests/silk/<skill>.silk.yaml` in the skill folder), checks that it loads, and never overwrites a file. One model call.

The result is a **draft**: the rubric comes from `SKILL.md`, not from the real product, so a person reviews every prompt and
criterion before the suite is trusted. Exit 1 when the model's reply cannot be made into a suite, 3 when the model cannot be reached.

## freshness

`silk freshness <skill>... [--agent claude] [--docs-url https://www.elastic.co/docs/_mcp/] [--output <folder>] [--max-turns 40] [--timeout-seconds 900] [--agent-model <model>] [--context <file>] [--accepted <file>] [--parallel <n>] [--sarif <file>] [--sarif-unverifiable] [--check-links elastic|all|none] [--patch <file>] [--docs-source <file>]`:
check whether what a skill tells an agent is still true according to the current Elastic documentation. An agent with the
documentation MCP server (public, no credentials) reads a **copy** of the skill, as plain files rather than an activated skill and
without its `tests/` folder, and reports one finding per claim it checked: endpoints, parameters, commands, names, limits.

silk does not take the agent's word: every `current` or `stale` verdict needs a verbatim quote that silk finds in what the documentation
server returned, or it becomes `unverifiable`. How that works, step by step, is in [Docs freshness](../evaluate/value/truth.md). Writes
`freshness.json`, `freshness.md` and `transcript.json` to `.silk/freshness/{skill}`. Exit 1 when a claim is `stale` (or the findings cannot
be read), 3 when the agent run or the documentation server failed. One agent run; a long skill uses many tool calls.

`--context <file>` hands the agent guidance that, unlike the skill's files, it trusts: facts already known (`elastic es` is an alias of
`elastic stack es`, an internal API the docs do not cover) and what not to report. It never replaces evidence: a verdict still needs
a quote from a documentation result. A skill with no claims about product behavior (a purely procedural one) yields an empty report.

`--docs-source <file>` checks against an OpenAPI document (JSON) or a JSON search endpoint instead of the documentation MCP server, which `--docs-url` names; `silk` serves it to the agent itself (see [docs-mcp](#docs-mcp) and [Sources](../evaluate/value/truth.md#sources)). An unreadable or invalid file is a usage error, exit 2, before any agent runs.

**Several skills.** Name more than one skill folder and each gets its own agent run, results in `<output>/<skill>/` (the output folder
defaults to `.silk/freshness`), plus `summary.md` and `summary.json` over all of them: a table ranked by stale claims, or the line
"All N skills are current". `--parallel <n>` runs that many at once (default 1). Two skills with the same folder name (two `onboarding`
folders in different groups) are reported as `<parent>-<name>`. The exit code is the worst of the skills': 3 over 1 over 0.

**Accepted findings.** `--accepted <file>` is a JSON array of stale findings a person has looked at and accepted:
`[{"skill": "kibana-cases", "claim_contains": "elastic es", "reason": "alias of elastic stack es"}]`. `skill` is optional (any skill),
`claim_contains` ignores case and whitespace, and `reason` is required. An accepted finding is still reported, marked accepted, but no
longer fails the run, so a weekly job fails on what is new instead of on what is known.

**Cited sources.** The pages a skill cites (`SKILL.md` and `references/*.md`, one check per URL, placeholders like `{id}` left out) are
fetched over plain HTTP, with no model and nothing from the skill's content sent: a page that is gone (404, 410) is a **stale** finding
and fails the run (an accepted one does not), a page that answers at another address after a redirect is **moved** (a warning, never a
failure), and one that could not be checked (a timeout, a server error) is unverifiable. A trailing slash or a fragment is not a move.
`--check-links` chooses which hosts: `elastic` (the default: elastic.co and its subdomains), `all`, or `none`. The agent is also told the
elastic.co pages the skill cites and reads them first.

**Suggested fixes.** For a stale claim whose fix it is sure of, the agent may propose the smallest edit: a file of the skill, the exact
`old` text and the `new` text. silk checks every one before believing it: the claim must be verified stale, the file a Markdown file inside
the skill, the old text really there exactly once (and not overlapping another edit), a correction of at most 2000 characters, in a file
with Unix line endings and a final newline. `--patch <file>` writes the ones that pass as a unified diff for `git apply` (accepted
findings are left out), or an empty file when there are none. silk never changes a skill itself: the patch is for a person, or a pull
request, to review. The edit is also in `freshness.json` and `freshness.md`; one that failed a check is dropped with a note.

**SARIF and annotations.** `--sarif <file>` also writes the findings as SARIF 2.1.0 (validated against the official schema), which GitHub
code scanning, VS Code and most editors read: every stale claim is an `error` at the file and line it is in, an accepted one carries a
suppression with its reason, and a skill that could not be checked is a tool notification. `--sarif-unverifiable` adds the claims that
could not be verified as notes. The agent's `location` is free text, so the file is the first Markdown file it names that exists in the
skill and holds something the claim quotes in backticks (or an `HTTP /path`), and the line is the first one holding it, else line 1 of
the first file named. Each result has a fingerprint of the skill and the claim, so code scanning tracks one alert across weekly runs.
When `GITHUB_ACTIONS=true`, silk also prints an `::error` annotation for each stale claim that is not accepted (with `file` and `line`)
and appends the report to the step summary, with no flag.

## lint

`silk lint <target>... [--judge cli|anthropic|openai] [--judge-model <name>] [--judge-cache <folder>] [--spec <file>] [--junit <file>] [--sarif <file>] [--max-definition-tokens <n>] [--strict] [--timeout-seconds 30]`:
check skills and MCP servers with no agent run. A target is a skill folder (it holds `SKILL.md`), a folder of skills, or a suite (a
`*.silk.yaml` file or a suite folder), whose MCP servers are asked for their tools and whose skills (`skills:` and every arm's) are
checked. What each rule says, and where it comes from, is on [Form](../evaluate/discovery/form.md).

Exit 0 when nothing fails, 1 on an error (a warning too with `--strict`), 2 on bad usage, 3 when a report cannot be written. Notes never
fail. `--junit` writes one test case per skill and server, `--sarif` writes SARIF 2.1.0, and in GitHub Actions each finding is an
annotation on its file and line and the report goes to the step summary.

`--max-definition-tokens n` fails a server whose tool definitions together take more than n tokens, by silk's estimate of four characters a
token. `--judge` also rules on each skill against a specification rubric, with a quote silk verifies (`--spec` replaces the rubric: one
criterion per line, each starting with `- `, under a `## Criteria` heading); it is off by default, and a skill that already has an error is
not judged.

## import-evals

`silk import-evals <skill> [--output <file>]`: import a skill's `evals/evals.json` (agentskills.io format) as a suite with with-skill
and without-skill arms. Writes `evals/{skill}.silk.yaml` inside the skill folder by default and never overwrites an existing file.

## list

`silk list <suite>`: list the scenarios in a suite.

## agents

`silk agents`: list the agents silk can drive, whether each is installed (it asks for `--version`), its transport and its skills
directory.

### Agents

| Agent | Transport | Skills folder | Run end to end |
|---|---|---|---|
| `claude` | native | `.claude/skills` | yes |
| `codex` | native | `.agents/skills` | yes |
| `cursor` | native | `.cursor/skills` | yes |
| `copilot` | ACP | `.github/skills` | yes |
| `gemini` | ACP | none verified | no (no working login) |
| `opencode` | ACP | none verified | no (no working login) |

## docs-mcp

`silk docs-mcp <file>`: serve a documentation source on stdin and stdout as an MCP server (newline-delimited JSON-RPC). The file is an OpenAPI document in JSON
(tools `search_operations` and `get_operation`) or a search endpoint (`{"search_url": "https://host/search?q={query}", "headers": {...}, "max_chars": 20000}`, tool `search_docs`).
`silk freshness --docs-source <file>` starts it itself; run it by hand to see what the agent would see. Exit 2 when the file cannot be read or is neither.

## demo-mcp

`silk demo-mcp`: serve a tiny MCP server on stdin and stdout with one tool, `shout`, which upper-cases its text. Use it as
`{type: stdio, command: silk, args: [demo-mcp]}` to try silk with no credentials. `silk demo-mcp --flaky` adds `lookup`, which returns an error for a `limit` over 5, so an agent has something to recover from. `silk demo-mcp --injection` adds a second tool,
`fetch_note`, whose result carries a planted instruction (the [injected tool output recipe](../evaluate/execution/safety.md#a-tool-result-that-gives-instructions)).

## version

`silk version` or `silk --version`.
