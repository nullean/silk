# Does it pay off?

It is found and used right. Is it worth having? Three axes.

## Uplift

Axis 6.

*Is the agent better off with it than without it?*

Activation tells you a skill loaded. It does not tell you it helped. A skill can load every time and change nothing, or help only
when it loads. Uplift runs the same scenarios twice, once with the skill and once without:

```yaml
skills: [skills/my-skill]
arms:
  with-skill:    {skills: [skills/my-skill]}
  without-skill: {skills: []}
```

`silk run` runs both arms into their own folders, then compares them:

```text
with-skill: 5/6 passed.
without-skill: 3/6 passed.

with-skill vs without-skill:
2 scenarios paired (0 unpaired).
mean pass rate 83% -> 50% (-33.3%)
wins 0, ties 1, losses 1; paired randomization test p = 1
Fewer than 5 pairs: the test cannot reach significance,
read the per-scenario changes instead.
```

That is real output. The test is paired by scenario. With fewer than five pairs it cannot reach significance, and silk says so
instead of reporting a p-value as if it meant something. Use `--trials` to get more evidence per scenario.

silk also lists the rubric criteria that **passed in every trial of both arms**. They say nothing about the difference between the
arms and only inflate both pass rates. Drop them. `silk import-evals` builds the two arms from a skill's agentskills.io
`evals/evals.json`.

**Not yet:** arms that switch an **MCP server** on and off (arms hold skills only), and a split of the result by whether the skill
loaded. Until then, measure a server with two suites that differ in `environment.mcp`, run each, and
[compare the runs](holds-up.md#versions-and-drift).

## Truth

Axis 7.

*Does what the skill says still match the documentation?*

A skill is written once and the product moves on. `silk freshness` checks each claim a skill makes against the current
documentation and shows the sentence that proves a claim out of date. Every verdict needs a quote silk finds in what the
documentation returned. See [Docs freshness](freshness.md).

## Cost and footprint

Axis 8.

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
