# Cost and footprint

Axis 8 of 10, under [Does it pay off?](index.md).

*What does it cost in turns, tokens and dollars?*

```yaml
checks:
  - max_turns: 8
  - max_tokens: 50000
  - max_cost_usd: 0.50
```

`silk run --max-cost-usd 5` stops a run once the reported cost passes the cap and exits 1.

**Partial.** Only Claude reports a cost, and Codex and Cursor report no turn count, so those checks **fail** for them instead of
passing unchecked. Latency is recorded but not checkable. The size of a tool's definitions or a skill's text is not measured.
