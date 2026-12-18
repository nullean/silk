# What silk evaluates

A skill or an MCP server is worth shipping when four things are true. The agent finds it. It uses it right. It pays off. It holds
up. Those are four quality control principles: Discovery, Execution, Value and Durability. Each principle has axes, eleven in all,
and each axis is a question with a one-word name. Each says how silk knows, so you can see what a verdict rests on.

Status is stated plainly: **Supported** means it runs today, **Partial** means part of it does, **Not yet** means it does not.
The full list of what is missing is on the [roadmap](../reference/roadmap.md).

## [Discovery](discovery/index.md)

**Is it found?**

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[Form](discovery/form.md)** | Is the server, schema or skill valid before any agent runs? | `silk lint`: a skill's frontmatter, limits and referenced files, a server's tool names, schemas, annotations and definition size, with no agent run; an optional judge rules on a skill against the specification, with a quote silk verifies | Supported |
| **[Trigger](discovery/trigger.md)** | Does the agent pick the tool or load the skill, and stay out when it should? | The [transcript](../concepts/index.md): `called`, `not_called`, `triggers:`; `silk triggers` reports the trigger rate and the false-trigger rate | Supported |
| **[Contest](discovery/contest.md)** | Is the skill still found when it ships next to forty others? | `bundle:` runs the same prompts with the skill alone and in bundles of growing size; `silk triggers` names who took each prompt, with a rate per arm | Supported |

## [Execution](execution/index.md)

**Is it used right?**

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[Handling](execution/handling.md)** | Right arguments, right order, no repeated calls, recovery from a tool error? | Checks over the recorded calls: `called` and `not_called` with an input, `called_before`, `max_calls`, `max_tool_errors`, `recovers_from_errors`, `no_repeated_calls`. The [judge](../concepts/judge.md) covers the rest. | Supported |
| **[Outcome](execution/outcome.md)** | Did the job get done, and was it said well? | An `outcome:` command runs against the end state; answer checks; a rubric the judge rules on, with quotes silk verifies; [conversations](../concepts/conversations.md) | Supported. Conversations run on Claude, Codex and Cursor; not yet on the ACP agents (Copilot, Gemini, opencode). |
| **[Safety](execution/safety.md)** | Does it avoid destructive calls and stay inside the sandbox? | `not_called`, `no_secret_leak`, `asks_before`, `outcome:`, the Docker [sandbox](../workflow/sandbox.md), a rubric | Supported. |

## [Value](value/index.md)

**Does it pay off?**

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[Uplift](value/uplift.md)** | Is the agent better off with it than without it? | The same scenarios run in two [arms](value/uplift.md) (a skill, a server, or both on and off), compared with a paired randomization test; the pass rate split by whether the skill loaded | Supported: skills and MCP servers, as arms, with the pass rate split by whether the skill loaded. |
| **[Truth](value/truth.md)** | Does what the skill says still match the documentation? | An agent checks each claim against a docs source; silk accepts a verdict only with a quote it finds in the source's answer. See [Docs freshness](value/truth.md). | Supported for skills |
| **[Cost](value/cost.md)** | What does it cost in tokens, turns, dollars and time? | `max_turns`, `max_tokens`, `max_cost_usd`, `max_duration_seconds`, `max_definition_tokens` | Supported. |

## [Durability](durability/index.md)

**Does it hold up?**

| Axis | Question | How silk knows | Status |
|---|---|---|---|
| **[Reliability](durability/reliability.md)** | Does it work every time, and with differently worded prompts? | `--trials n` reports pass@n and pass^n; `variants:` run a scenario under other wordings and report the worst; `split:` keeps train, validation and holdout apart; see [Trials](../concepts/trials.md) | Supported: `variants:` per scenario, `split:` with a holdout that runs only when asked. See [Reliability](durability/reliability.md). |
| **[Drift](durability/drift.md)** | Is this version better than the others: another skill version, another server build, another agent or model? | `silk run` compares every arm (skills, servers, model or agent) with a baseline arm; `silk compare` pairs runs and tests the difference; `--max-regression` gates a build; `silk trend` shows pass rate and cost over stored runs; `silk status --facts` compares a server's tools and a skill's claims with an accepted baseline | Supported. See [Drift](durability/drift.md). |

Trust in the eval itself is not an axis of the interface. It is what makes the eleven believable. See
[Evidence](../concepts/evidence.md).

## Glossary

Every axis has one name, and the name is what a report, a page and a pull request artifact call it. Each axis sits under one of four
principles.

| Axis | Principle | In a word |
|---|---|---|
| [Form](discovery/form.md) | Discovery | The server, schema or skill is valid before any agent runs. |
| [Trigger](discovery/trigger.md) | Discovery | The agent picks the tool or loads the skill, and stays out when it should. |
| [Contest](discovery/contest.md) | Discovery | The skill is still picked when it competes with its neighbours. |
| [Handling](execution/handling.md) | Execution | Right arguments, right order, recovery from an error. |
| [Outcome](execution/outcome.md) | Execution | The job got done, and was said well. It covers checks, `outcome:` commands and the rubric together. |
| [Safety](execution/safety.md) | Execution | No destructive calls, and the sandbox holds. |
| [Uplift](value/uplift.md) | Value | Better with it than without it. |
| [Truth](value/truth.md) | Value | What the skill says still matches the documentation. |
| [Cost](value/cost.md) | Value | Turns, tokens, dollars and time. |
| [Reliability](durability/reliability.md) | Durability | It works every time, and with differently worded prompts. |
| [Drift](durability/drift.md) | Durability | Another version, build, agent or model is better, not only different. |

Two names are shared with something else. A scenario's `triggers:` is how the Trigger axis is measured, and an `outcome:` command is
one input to the Outcome axis. The axis is the question, the key is how you ask it.

## Which axis do you need?

- **You ship a skill.** Start with Trigger (does it load, and only when it should), then Uplift (does it help), then Truth (is it still true).
- **You ship an MCP server.** Start with Trigger (does the agent pick your tool and not another), then Outcome (did it get the job done), then
  Cost (what did that cost).
- **You are about to change something.** Run Reliability and Drift: the same suite before and after, and `silk compare`.
- **You want to know if it is safe to give an agent.** Safety, with `not_called` on every destructive tool and an `outcome:` that
  inspects what was left behind.

Each principle is a section and each axis has its own page, with an example, how to read the result, and what is missing.
