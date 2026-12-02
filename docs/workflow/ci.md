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

:::{note}
silk has no published release yet, so there is no install step to show. Build the tool from source with `mise run build`.
:::
