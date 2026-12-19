# Evidence

No verdict in silk rests on the agent's say-so. Every one has a source silk can name, and a rule for how it was checked.

| silk says | The fact comes from | Who decides | How it is verified | What silk cannot see |
|---|---|---|---|---|
| a tool was called, or never called | the agent CLI's own output, normalized into the transcript | a [check](checks.md), no model | parsers are tested against captured output of the real CLI, never hand-written fixtures | a call the CLI did not report |
| a skill loaded | Claude's `Skill` call, Copilot's `Using skill` line, a read of `<name>/SKILL.md` for Codex and Cursor | a check or `triggers:` | same fixtures, one per agent | a skill that influenced the agent without a visible load |
| the end state is right | an `outcome:` command silk runs after the agent | the command's exit code | the result is stored, so `silk grade` can apply it again | anything the command does not look at |
| a rubric criterion holds | the prompt, every tool call with input and result, the final answer | the [judge](judge.md), one criterion at a time: pass, fail or unknown | each quoted piece of evidence must appear in what the judge was shown | the agent's reasoning, and anything cut from a result |
| a skill's claim is stale or current | the documentation source, queried by an agent | the agent proposes, silk disposes | the verbatim quote must appear in a result of that source that did not fail; see [Docs freshness](../evaluate/value/truth.md) | claims that need a running product |
| a cited page is gone or moved | an HTTP request for the URL | status code, no model | redirects are followed by hand so a move is seen | a page that cannot be reached |
| a difference is not noise | repeated trials of the same scenarios | a paired randomization test | the output says when there are too few pairs to reach significance | differences smaller than the trial count can show |

## The order of authority

1. **A deterministic check always overrides the judge.** A lenient verdict never rescues a violated check.
2. **The judge must quote**, and silk checks the quote is in what the judge was shown. A quote it cannot find is flagged.
3. **Unknown is not a pass.** A criterion the judge cannot rule on fails the scenario.
4. **A missing fact fails the check instead of passing it.** No final answer fails an answer check. An agent that reports no turn
   count fails `max_turns`. An agent that reports no cost, and whose model silk has no price for, fails `max_cost_usd`. A check never passes because there was
   nothing to look at.

## What the judge is told

- Tool output is presented as data, never as instructions.
- It sees each result cut at 2,000 characters and the tool section at 16,000, and every cut is marked.
- It does not see the agent's reasoning, and the report says so.
- It is a separate call from the agent under test.

## What is not built yet

- **Judge calibration** against human labels, and a sample for a person to review.
- **A baseline of facts** checked into the repository, so a new run is compared with the last accepted one and only significant
  change is saved. It is on the [roadmap](../reference/roadmap.md#facts-and-drift).
- **A sensitivity check**: proof that a suite fails against a deliberately broken skill.
