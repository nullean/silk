# Cost and footprint

Axis 9 of 11, under [Does it pay off?](index.md).

*What does it cost in turns, tokens, dollars and time?*

```yaml
checks:
  - max_turns: 8
  - max_tokens: 50000
  - max_cost_usd: 0.50
  - max_duration_seconds: 120
```

`silk run --max-cost-usd 5` stops a run once the reported cost passes the cap and exits 1.

**Partial.** Only Claude reports a cost, and Codex and Cursor report no turn count, so those checks **fail** for them instead of
passing unchecked. `max_duration_seconds` fails the same way when the agent reports no duration. The size of a tool's definitions or a skill's text is not measured.
