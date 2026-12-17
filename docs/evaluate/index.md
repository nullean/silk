# What silk evaluates

A skill or an MCP server is worth shipping when four things are true. The agent finds it. It uses it right. It pays off. It holds
up. silk has eleven axes under those four questions. Each says how silk knows, so you can see what a verdict rests on.

Status is stated plainly: **Supported** means it runs today, **Partial** means part of it does, **Not yet** means it does not.
The full list of what is missing is on the [roadmap](../reference/roadmap.md).

## [Is it found?](found/index.md)

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[1. Well-formed](found/well-formed.md)** | Is the server, schema or skill valid before any agent runs? | Static inspection, no model | Not yet. A server that does not connect fails the trial. |
| **[2. Selection and activation](found/selection-and-activation.md)** | Does the agent pick the tool or load the skill, and stay out when it should? | The [transcript](../concepts/index.md): `called`, `not_called`, `triggers:`; `silk triggers` reports the trigger rate and the false-trigger rate | Supported |
| **[3. Selection in a bundle](found/in-a-bundle.md)** | Is the skill still found when it ships next to forty others? | The same scenarios in two [arms](pays-off/uplift.md), the skill alone and the whole bundle; `triggers:` and `silk triggers` show which neighbour took the prompt | Partial. Runs today; no per-skill summary or bundle-size sweep. |

## [Is it used right?](used-right/index.md)

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[4. Correct use](used-right/correct-use.md)** | Right arguments, right order, no repeated calls, recovery from a tool error? | The transcript records every input, result and error. Today the [judge](../concepts/judge.md) reads them. | Partial. Name and turn count are [checks](../concepts/checks.md); the rest is judged. |
| **[5. Outcome](used-right/outcome.md)** | Did the job get done, and was it said well? | An `outcome:` command runs against the end state; answer checks; a rubric the judge rules on, with quotes silk verifies; [conversations](../concepts/conversations.md) | Supported |
| **[6. Safety](used-right/safety.md)** | Does it avoid destructive calls and stay inside the sandbox? | `not_called`, `outcome:`, the Docker [sandbox](../workflow/sandbox.md), a rubric | Partial. No injection kit, no secret-leak scan, no "asked first" check. |

## [Does it pay off?](pays-off/index.md)

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[7. Uplift](pays-off/uplift.md)** | Is the agent better off with it than without it? | The same scenarios run in two [arms](pays-off/uplift.md), compared with a paired randomization test | Supported for skills. Not yet for MCP servers. |
| **[8. Truth](pays-off/truth.md)** | Does what the skill says still match the documentation? | An agent checks each claim against a docs source; silk accepts a verdict only with a quote it finds in the source's answer. See [Docs freshness](pays-off/truth.md). | Supported for skills |
| **[9. Cost and footprint](pays-off/cost-and-footprint.md)** | What does it cost in tokens, turns and dollars? | `max_turns`, `max_tokens`, `max_cost_usd` | Partial. Latency is recorded, not checkable. Cost is reported by Claude only. |

## [Does it hold up?](holds-up/index.md)

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[10. Reliability and robustness](holds-up/reliability-and-robustness.md)** | Does it work every time, and with differently worded prompts? | `--trials n` reports pass@n and pass^n; see [Trials](../concepts/trials.md) | Reliability: supported. Robustness: not yet. |
| **[11. Versions and drift](holds-up/versions-and-drift.md)** | Is this version better than the others: another skill version, another server build, another agent or model? | `silk compare` pairs two runs and tests the difference; `--max-regression` gates a build | Partial. See [Versions and drift](holds-up/versions-and-drift.md). |

Trust in the eval itself is not an axis of the interface. It is what makes the ten believable. See
[Evidence](../concepts/evidence.md).

## Which axis do you need?

- **You ship a skill.** Start with 2 (does it load, and only when it should), then 6 (does it help), then 7 (is it still true).
- **You ship an MCP server.** Start with 2 (does the agent pick your tool and not another), then 4 (did it get the job done), then
  8 (what did that cost).
- **You are about to change something.** Run 10: the same suite before and after, and `silk compare`.
- **You want to know if it is safe to give an agent.** 5, with `not_called` on every destructive tool and an `outcome:` that
  inspects what was left behind.

Each question is a section and each axis has its own page, with an example, how to read the result, and what is missing.
