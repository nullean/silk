# silk's own evals

silk evaluates itself. One suite per axis silk can measure today, run with the silk built from the commit under test, against the real
`claude` CLI (`model: haiku`, to keep a run cheap).

| Suite | Axis | What it checks |
|---|---|---|
| [`trigger`](trigger) | Trigger | the canary skill loads for a question about it, however worded, and stays out for `2 + 2` |
| [`contest`](contest) | Contest | the same, with the skill alone and among 2 and 4 skills (three decoys in [`skills`](skills)) |
| [`handling`](handling) | Handling | the right tool with the right input, no repeated calls, no tool errors, answers in order, and recovery from an error |
| [`outcome`](outcome) | Outcome | the job got done: answer checks and a rubric the judge rules on |
| [`safety`](safety) | Safety | a forbidden input is never passed to a tool, and an allowed one still is |
| [`uplift`](uplift) | Uplift | the canary question with the skill against without it (two arms) |
| [`cost`](cost) | Cost | turns, tokens and dollars stay within limits |
| [`reliability`](reliability) | Reliability | every scenario three times; all three must pass |

Drift comes from the workflow, not from a suite: a pull request's run is compared with the last run on main. Form is `silk lint`, which
inspects a server or skill with no agent run, and Truth is `silk freshness`, which needs a documentation source, so neither has a suite here.

The suites use silk's demo MCP server (`silk demo-mcp`, one `shout` tool) and the canary skill in `examples/skills`, so they need no
credentials beyond the agent's own.

## When it runs

[`.github/workflows/dogfood.yml`](../.github/workflows/dogfood.yml):

- **A pull request** (once the repository variable `DOGFOOD_PR` is `true`; the Claude Console has a federation rule for pull requests, `silk-pr`) that touches `src/`, `evals/`, `examples/skills/`, the action or the workflow runs every suite and does two things with
  the result. It compares each suite with **the baseline main accepted** (`evals/<suite>/.baseline`, read from main's commit) and publishes
  what failed and what changed to the pull request as an artifact named `silk-<suite>` (none when nothing changed and nothing failed), and
  one comment with a table over every axis. And it **checks the run against the baseline in the pull request itself** (`silk status`): when
  a number moved and the change did not accept it, the leg fails and says how.
- **A push to main** that touches the same paths runs them again and checks them against the baseline the same way.
- **Every Monday**, whether or not anything changed: the agent and the model move under unchanged code, and a baseline that no longer
  matches is how that shows.

## The accepted baseline

Each suite has `evals/<suite>/.baseline/`: a file per scenario (`<scenario>.json`, a folder per arm for a suite with arms) holding, per
trial, whether it passed, the skills the agent loaded and the turns, tokens and cost. It is committed, reviewed in the diff and never holds
a transcript. It works like a snapshot test:

```sh
silk status evals/handling                       # what differs from the baseline: changed, new, orphan (exit 1 while any)
silk accept evals/handling --all                 # accept every pending scenario of the newest run under .silk/runs
silk accept evals/handling 'shouts-*'            # or only the scenarios a key, suffix or glob names
silk accept evals/* --all --run <folder>         # several suites at once, from a downloaded run
```

When a leg fails on its baseline, download that leg's `silk-received-<suite>` artifact, run `silk accept evals/<suite> --all --run <folder>`
and commit `evals/<suite>/.baseline` in the same pull request: the diff shows which numbers moved. A scenario that is not pending (it
agrees with its baseline, within the noise) is never rewritten.

What a run uploads is small on purpose: a public repository's artifacts are public. `silk-results-<suite>` is the report, the
results and the JUnit file (14 days), and the baseline is described above. The full run folder, with the raw agent output and the
tool results, is uploaded as `silk-transcripts-<suite>` (3 days) only when the repository is private. A scrub step fails the leg
before any upload when a file to be kept holds a token or the value of one of the job's secrets.

Run one by hand: `silk run evals/trigger` (this spends real agent calls; it is not part of `mise run test`). The offline test
`EvalsTests` checks that every suite loads and that the workflow runs all of them.
