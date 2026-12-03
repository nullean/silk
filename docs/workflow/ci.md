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

- **Cap the spend.** `--max-cost-usd` stops a run once the reported cost passes the cap. Only Claude reports a cost.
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

```yaml
- run: silk run suites/my-mcp.silk.yaml --trials 3 --junit results.xml
- uses: actions/upload-artifact@v4   # or a JUnit reporter action of your choice
  if: always()
  with:
    name: silk-results
    path: |
      results.xml
      .silk/runs
```

:::{note}
Install the tool in a job with `dotnet tool install -g Nullean.Silk.Cli`. `0.0.1` is on nuget.org but predates `--junit` and the GitHub
Actions output above; use a build from `main` (`mise run build`) until the next release.
:::
