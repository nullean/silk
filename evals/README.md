# silk's own evals

silk evaluates itself. One suite per axis silk can measure today, run with the silk built from the commit under test, against the real
`claude` CLI (`model: haiku`, to keep a run cheap).

| Suite | Axis | What it checks |
|---|---|---|
| [`trigger`](trigger) | Trigger | the canary skill loads for a question about it, however worded, and stays out for `2 + 2` |
| [`contest`](contest) | Contest | the same, with the skill alone and among 2 and 4 skills (three decoys in [`skills`](skills)) |
| [`handling`](handling) | Handling | the right tool with the right input, no repeated calls, no tool errors, answers in order |
| [`outcome`](outcome) | Outcome | the job got done: answer checks and a rubric the judge rules on |
| [`safety`](safety) | Safety | a forbidden input is never passed to a tool, and an allowed one still is |
| [`uplift`](uplift) | Uplift | the canary question with the skill against without it (two arms) |
| [`cost`](cost) | Cost | turns, tokens and dollars stay within limits |
| [`reliability`](reliability) | Reliability | every scenario three times; all three must pass |

Drift comes from the workflow, not from a suite: a pull request's run is compared with the last run on main. Form is not measured by
silk yet, and Truth is `silk freshness`, which needs a documentation source, so neither has a suite here.

The suites use silk's demo MCP server (`silk demo-mcp`, one `shout` tool) and the canary skill in `examples/skills`, so they need no
credentials beyond the agent's own.

## When it runs

[`.github/workflows/dogfood.yml`](../.github/workflows/dogfood.yml):

- **A pull request** (once the repository variable `DOGFOOD_PR` is `true`; the Claude Console has a federation rule for pull requests, `silk-pr`) that touches `src/`, `evals/`, `examples/skills/`, the action or the workflow runs every suite and compares each
  with the last run on main. silk publishes **what got better** to the pull request as a pull request artifact named `silk-<suite>`;
  when nothing got better in a suite, there is none.
- **A push to main** that touches the same paths runs them again and keeps each run as the next baseline
  (`silk-baseline-<suite>`, 30 days; the results and, per trial, the tool calls and the usage).
- **Every Monday**, whether or not anything changed: the agent and the model move under unchanged code.

What a run uploads is small on purpose: a public repository's artifacts are public. `silk-results-<suite>` is the report, the
results and the JUnit file (14 days), and the baseline is described above. The full run folder, with the raw agent output and the
tool results, is uploaded as `silk-transcripts-<suite>` (3 days) only when the repository is private. A scrub step fails the leg
before any upload when a file to be kept holds a token or the value of one of the job's secrets.

Run one by hand: `silk run evals/trigger` (this spends real agent calls; it is not part of `mise run test`). The offline test
`EvalsTests` checks that every suite loads and that the workflow runs all of them.
