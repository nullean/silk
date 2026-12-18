# In CI

silk's exit codes mean something:

| Code | Meaning |
|---|---|
| 0 | every scenario passed |
| 1 | a scenario failed, a `--max-cost-usd` cap was hit, or `compare --max-regression` found a regression |
| 2 | usage error or an invalid suite |
| 3 | an agent run itself failed (could not start, timed out, no result) or the report could not be written |

So a job can be as small as:

```sh
silk run suites/my-mcp.silk.yaml --trials 3 --max-cost-usd 5 --output run
silk compare baseline-run run --max-regression 0.1
```

- **Cap the spend.** `--max-cost-usd` stops a run once the cost passes the cap. Claude reports a cost; for Codex and Cursor it counts only when you name a priced model with `--agent-model`, and the figure is an estimate.
- **Keep the baseline.** Store `results.json` from a known-good run (an artifact or a committed file) and compare against it.
- **Secrets are environment variables.** The suite names them (`env:MCP_TOKEN`); give them to the job from your CI's secret store.
  silk never prints them.
- **Runs spend real calls and need a logged-in agent CLI or an API key.** That is why silk's own CI never runs them: its tests use a
  fake agent. Run live checks on a schedule or on demand rather than on every push.

## Reports for CI systems

**JUnit.** `--junit results.xml` on `run` or `grade` writes the results as JUnit XML, which GitHub, GitLab, Jenkins and most test
reporters read. Each scenario is a test case (with several trials, one per trial, named `id (trial n)`; each arm is its own test
suite). A failed check, a failed `outcome:` command or a rubric criterion that failed is a `failure` whose text lists every problem
with the judge's quoted evidence. **A criterion the judge ruled `unknown` is a failure too**, as it does not pass. A run that produced no
answer (could not start, timed out) is an `error`. The agent's tool calls, usage and final answer go in `system-out`.

**GitHub Actions.** When `GITHUB_ACTIONS=true`, silk needs no flag: it prints an `::error` annotation for each failed scenario (with the
suite file as the annotation's file, when it is inside `GITHUB_WORKSPACE`) and appends the markdown report to the job's step summary
(`GITHUB_STEP_SUMMARY`), cut at GitHub's size limit with a note. GitHub shows at most ten annotations per step; the step summary has every
failure. Neither output holds a secret: the report never does.

**Pull request artifact.** `--pr-artifact --baseline <earlier run folder>` on `run` or `grade` publishes what failed and the axes that got better or worse as an
HTML page on the pull request's Artifacts tab (GitHub's public preview), and nothing when nothing changed and nothing failed; see
[the action](github-action.md#what-changed-on-the-pull-request) for the axes, the setup and what it refuses. By hand, run it in a
`pull_request` job with `GITHUB_TOKEN: ${{ github.token }}` in the step's `env` and `pull-requests: write` in the job's permissions.

**Accepted baselines.** `silk accept <suite> --all` records what a run did as `<suite>/.baseline`, one small file per scenario, committed with
the change that moved the numbers; `silk status <suite>` exits 1 while the run differs from it. Run the agent, then `silk status`, in the
job: a pull request that changes a number without accepting it fails, and one that accepts it shows the numbers in its diff. Compare a
pull request's run with the baseline *main* accepted (`--baseline <main's .baseline>`) to publish what changed. See
[the commands](../reference/commands.md#status-and-accept).

**Lint** (what it checks: [Form](../evaluate/discovery/form.md)). `silk lint skills/* tests/docs.silk.yaml --junit lint.xml --sarif lint.sarif`
needs no agent and no credentials unless a server asks for them, so it can run on every pull request. In GitHub Actions each finding is an
annotation on its file and line. Add `--max-definition-tokens` to keep a server's tool list from growing unnoticed.

**Freshness** (how it works: [Docs freshness](../evaluate/value/truth.md)). `silk freshness skills/*/* --sarif freshness.sarif --parallel 4` checks every skill against the current documentation. In
GitHub Actions the stale claims appear as annotations on the skill's files, and `github/codeql-action/upload-sarif` can put them in the
code scanning tab (with `security-events: write`). Pass `--accepted` so the job fails on new stale claims only.

## A complete workflow

On GitHub, [the action](github-action.md) does the install, the run and the upload in one step. The same thing by hand:

This runs a suite on demand and weekly, writes JUnit and the run folder, and uploads both. It was linted with zizmor, whose only finding is its low-severity
notice about installing a package outside a lockfile (the `npm install`, which is pinned to a version), and it has **not** been run: the
first run in your repository is the check.

```yaml
name: silk

# Real agent runs spend real calls, so this runs on demand and on a schedule, not on every push.
on:
  workflow_dispatch:
  schedule:
    - cron: "17 5 * * 1"

permissions:
  contents: read

jobs:
  evaluate:
    runs-on: ubuntu-latest
    timeout-minutes: 30
    steps:
      - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          persist-credentials: false

      # The agent under test and the judge's default backend are both the claude CLI.
      - name: Install the agent and silk
        run: |
          npm install --global @anthropic-ai/claude-code@2.1.334
          dotnet tool install --global Nullean.Silk.Cli --version 0.7.0
          echo "$HOME/.dotnet/tools" >> "$GITHUB_PATH"

      # In GitHub Actions silk needs no flag for annotations and the step summary: it detects GITHUB_ACTIONS.
      - name: Run the suite
        env:
          ANTHROPIC_API_KEY: ${{ secrets.ANTHROPIC_API_KEY }}
          MCP_TOKEN: ${{ secrets.MCP_TOKEN }} # a suite names secrets as env:MCP_TOKEN; silk never prints them
        run: silk run suites/my-mcp.silk.yaml --trials 3 --max-cost-usd 5 --junit results.xml --output run

      # JUnit goes to a reporter of your choice; the folder holds report.md and every transcript.
      - uses: actions/upload-artifact@cf430e030ddbb5b0abf93d22962f4752f3646cd9 # v7.0.2
        if: always()
        with:
          name: silk-results
          path: |
            results.xml
            run
          retention-days: 14
```

- **Secrets:** `ANTHROPIC_API_KEY` is what the `claude` CLI and silk's default judge (`claude -p`) log in with in CI. Give the job only the
  secrets the suite names with `env:`.
- **Annotations and the summary** need no step: silk emits them because `GITHUB_ACTIONS=true`.
- **A JUnit reporter** turns `results.xml` into a check run or a pull request comment; pick the action you already trust and pin it by
  commit SHA. silk only writes the file.
- **Pin the versions** of the agent CLI and of silk: an eval result is only comparable to another run of the same versions.

:::{note}
Install the tool in a job with `dotnet tool install -g Nullean.Silk.Cli`, or with `npm install -g @nullean/silk` where the job has Node but no .NET (`--junit` and the GitHub Actions output need 0.1.0 or later).
:::
