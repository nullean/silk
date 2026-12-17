# Uplift

Axis 7 of 11, under [Does it pay off?](index.md).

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
[compare the runs](../holds-up/versions-and-drift.md).
