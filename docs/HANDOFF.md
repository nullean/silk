# silk

Drive a real agent CLI (or, later, the Agent SDK) against a target, grade the transcript with an LLM-judge call
against a written rubric, and back it with deterministic structural checks that override a lenient judge. A
generalization of the agentic-eval harness first built in `elastic/mcp-elastic-co-tests` (see
`src/McpElastic.Agentic/` there for the working prototype) and of an earlier, separate harness built for
Elasticsearch relevance and query-judgement/diagnosis evals. Same ecosystem as [nullean/runna](https://github.com/nullean/runna),
[nullean/argh](https://github.com/nullean/argh) and [Nullean.Snapshots](https://github.com/nullean/snapshots) -
same maintainer, same conventions (mise-driven, Runna.Fs build scripts, central package management).

## Handoff prompt

> Design and build a .NET library (and a thin CLI) that generalizes two existing one-off eval harnesses into a
> reusable "agent skills eval" framework:
>
> 1. `mcp-elastic-co-tests`'s `src/McpElastic.Agentic/` - drives Claude Code non-interactively
>    (`claude -p --output-format stream-json --verbose --strict-mcp-config --mcp-config <file>
>    --permission-mode bypassPermissions`) per scenario, parses the stream-json transcript into tool calls
>    (stripping the `mcp__<server>__` prefix Claude Code adds), grades the transcript with a second `claude -p`
>    call against a scenario's free-text success criteria, and runs a deterministic structural check
>    (required/forbidden tool calls) that always overrides a lenient judge verdict.
> 2. [the Elasticsearch relevance/query-judgement/diagnosis harness - ask the user for its location/repo, it
>    hasn't been pulled into this handoff yet]
>
> Core abstractions needed: a `Scenario` (prompt, success criteria, required/forbidden actions, arbitrary setup/
> teardown hooks), an `AgentRunner` (today: shell out to an agent CLI and parse its transcript format; keep the
> seam generic rather than building a second backend speculatively), a `Judge` (LLM-graded verdict against a
> rubric, with the judge prompt's limitations made explicit - e.g. today it sees tool names/inputs/error status
> but not full tool *results*, which is a known, not-yet-built follow-up), a `StructuralCheck`, and a `Report`.
>
> Conventions to match: .NET 11, mise for bootstrap/env/tasks, nullean/runna (Runna.Fs, F# build scripts) for
> scripting, nullean/argh for the CLI surface, central package management. Pull the existing code from
> `src/McpElastic.Agentic/` in mcp-elastic-co-tests as the starting point and generalize it - do not redesign
> from scratch. Everything should flow through tests the way Nullean.Snapshots suites do elsewhere in that
> ecosystem: offline, mutation-tested unit coverage for the parser/judge/structural-check logic, with live runs
> kept explicitly opt-in and separately categorized.

(To be refined once the ES relevance/query-judgement harness is linked in - the prompt above flags that gap
honestly rather than guessing at its shape.)
