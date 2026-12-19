# Uplift

Part of the [Value](index.md) principle.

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

## An MCP server on and off

An arm may replace the suite's servers (`mcp:`; `{}` means none), so the same comparison measures a **server**:

```yaml
environment:
  mcp:
    docs: {type: http, url: "env:DOCS_URL"}
arms:
  with-server: {}
  without-server: {mcp: {}}
```

Both arms run the same scenarios and are compared as above. An arm can switch a server and a skill together, or vary the model
or agent (see [Drift](../durability/drift.md)). A scenario that needs the server will fail in the arm without it, and that is the
uplift: put checks such as `called` on the scenarios that should use it, and the comparison shows how many passes the server buys.

## Did the skill load?

For every arm that gives the agent skills, `silk run` also splits the arm's trials by whether the agent loaded one of them (the
same detection as `silk triggers`), prints it, and keeps it in that arm's `report.md`:

```text
pass rate by whether the skill loaded (trials where it did are not a random half, so this is a lead, not proof):
  skill loaded      100% (4/4; 95% between 51% and 100%)
  skill not loaded  50% (1/2; 95% between 9% and 91%)
  loaded minus not loaded: +50%
```

A skill that never loads cannot have helped, and the split says so; a skill that loads every trial leaves nothing to split by.
The trials where the skill loaded are the ones where the agent chose it, so the difference is a lead. The comparison with the arm
without it is the evidence of uplift.
