# Cost

Part of the [Value](index.md) principle.

*What does it cost in turns, tokens, dollars and time?*

```yaml
checks:
  - max_turns: 8
  - max_tokens: 50000
  - max_cost_usd: 0.50
  - max_duration_seconds: 120
```

`silk run --max-cost-usd 5` stops a run once the reported cost passes the cap and exits 1.

**Supported**, with estimates where an agent reports no cost.

| | Claude | Codex | Cursor |
|---|---|---|---|
| Turns | reported | tool calls plus the closing answer | distinct model calls it tags |
| Tokens | reported | reported | reported |
| Dollars | reported | **estimated** from a price table | **estimated** from a price table |
| Time | reported | measured by silk (the whole process) | reported |

The estimate needs a model silk has a price for, named with `--agent-model` (or `model:` in the suite): today `gpt-5.6-sol`,
`gpt-5.6-terra` and `gpt-5.6-luna`, at the standard short-context rates on OpenAI's model pages, read on 2026-12-18 (cached input at its
rate, cache writes at 1.25 times input, a prompt over 272,000 tokens at 2 times input and 1.5 times output). Reports, JUnit and
`results.json` label the figure "(estimated)". Without a named, priced model, `max_cost_usd` **fails** and says so; Cursor's own
`Auto` and its display names have no price. A plan that bills differently from list prices makes the estimate wrong, which is why it is
never shown as a reported cost. The table is in `Scoring/ModelPrices.cs`; adding a model is one line and a source.

## The size of a tool's definitions

```yaml
checks:
  - max_definition_tokens: 3000                      # all the suite's servers together
  - max_definition_tokens: {server: docs, tokens: 2500}
```

Every tool a server lists is put in the agent's context, whether or not it is used. `max_definition_tokens` asks each server for its
tools once per run (the way [`silk lint`](../discovery/form.md) does), adds up the name, description, schema and annotations at four
characters a token, and fails over the limit. A server that cannot be reached fails the check with the reason; `silk grade` starts the
servers again to measure. Elastic's documentation server (nine tools) measures about 2,100.
