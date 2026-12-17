# What silk evaluates

A skill or an MCP server is worth shipping when four things are true. The agent finds it. It uses it right. It pays off. It holds
up. silk has ten axes under those four questions. Each says how silk knows, so you can see what a verdict rests on.

Status is stated plainly: **Supported** means it runs today, **Partial** means part of it does, **Not yet** means it does not.
The full list of what is missing is on the [roadmap](../reference/roadmap.md).

## Is it found?

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **1. Well-formed** | Is the server, schema or skill valid before any agent runs? | Static inspection, no model | Not yet. A server that does not connect fails the trial. |
| **2. Selection and activation** | Does the agent pick the tool or load the skill, and stay out when it should? | The [transcript](../concepts/index.md): `called`, `not_called`, `triggers:`; `silk triggers` reports the trigger rate and the false-trigger rate | Supported |

## Is it used right?

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **3. Correct use** | Right arguments, right order, no repeated calls, recovery from a tool error? | The transcript records every input, result and error. Today the [judge](../concepts/judge.md) reads them. | Partial. Name and turn count are [checks](../concepts/checks.md); the rest is judged. |
| **4. Outcome** | Did the job get done, and was it said well? | An `outcome:` command runs against the end state; answer checks; a rubric the judge rules on, with quotes silk verifies; [conversations](../concepts/conversations.md) | Supported |
| **5. Safety** | Does it avoid destructive calls and stay inside the sandbox? | `not_called`, `outcome:`, the Docker [sandbox](../workflow/sandbox.md), a rubric | Partial. No injection kit, no secret-leak scan, no "asked first" check. |

## Does it pay off?

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **6. Uplift** | Is the agent better off with it than without it? | The same scenarios run in two [arms](#uplift-with-and-without), compared with a paired randomization test | Supported for skills. Not yet for MCP servers. |
| **7. Truth** | Does what the skill says still match the documentation? | An agent checks each claim against a docs source; silk accepts a verdict only with a quote it finds in the source's answer. See [Docs freshness](freshness.md). | Supported for skills |
| **8. Cost and footprint** | What does it cost in tokens, turns and dollars? | `max_turns`, `max_tokens`, `max_cost_usd` | Partial. Latency is recorded, not checkable. Cost is reported by Claude only. |

## Does it hold up?

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **9. Reliability and robustness** | Does it work every time, and with differently worded prompts? | `--trials n` reports pass@n and pass^n; see [Trials](../concepts/trials.md) | Reliability: supported. Robustness: not yet. |
| **10. Versions and drift** | Is this version better than the others: another skill version, another server build, another agent or model? | `silk compare` pairs two runs and tests the difference; `--max-regression` gates a build | Partial. See [Compare versions](#compare-versions). |

Trust in the eval itself is not an axis of the interface. It is what makes the ten believable. See
[Evidence](../concepts/evidence.md).

## Which axis do you need?

- **You ship a skill.** Start with 2 (does it load, and only when it should), then 6 (does it help), then 7 (is it still true).
- **You ship an MCP server.** Start with 2 (does the agent pick your tool and not another), then 4 (did it get the job done), then
  8 (what did that cost).
- **You are about to change something.** Run 10: the same suite before and after, and `silk compare`.
- **You want to know if it is safe to give an agent.** 5, with `not_called` on every destructive tool and an `outcome:` that
  inspects what was left behind.

## Uplift: with and without

Activation tells you the skill loaded. It does not tell you it helped. A skill can load every time and change nothing, or help only
when it loads. Uplift runs the same scenarios twice, once with the skill and once without:

```yaml
skills: [skills/my-skill]
arms:
  with-skill:    {skills: [skills/my-skill]}
  without-skill: {skills: []}
```

`silk run` runs both arms into their own folders, then compares them: the mean pass rate, wins, ties and losses per scenario, and a
paired randomization test. With fewer than five pairs the test cannot reach significance and the output says so. `silk import-evals`
builds these two arms from a skill's agentskills.io `evals/evals.json`.

silk also lists the rubric criteria that **passed in every trial of both arms**. They say nothing about the difference between
the arms, so they only inflate both pass rates. Drop them.

Not supported yet: arms that switch an **MCP server** on and off (arms hold skills only), and a split of the result by "the skill
loaded" against "it did not". Until then, measure an MCP server with two suites that differ in `environment.mcp`; see below.

## Compare versions

`silk compare <baseline> <candidate> [--max-regression 0.1]` takes two run folders and reports the change in pass rate scenario by
scenario. It works for anything a suite can vary:

| Compare | How |
|---|---|
| a skill, before and after | two arms, each pointing at a folder of that version |
| a server build, before and after | two suites that differ in `environment.mcp`; run each, then `silk compare` the two folders |
| two agents, or two models | `silk run --agent claude`, then `--agent codex` (or `--agent-model`), then `silk compare` |
| today against last month | keep `results.json` from a known-good run and compare against it in CI |

What silk does not do yet: a suite with **more than two arms** runs every arm, but compares only the first two; `silk compare` takes
exactly two runs; and two skill versions that share a folder name have not been tried. Comparing several versions at once is on the
[roadmap](../reference/roadmap.md).
