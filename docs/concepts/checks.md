# Checks

Checks are facts, decided without an LLM. Any violated check fails the scenario, whatever the judge says. A scenario with checks (or `triggers`) but no rubric and no `success_criteria` is graded by them alone: the judge is not called, and the report says "graded by the scenario's checks only".

| Check | Passes when |
|---|---|
| `called: es/execute_read` | the agent called that tool (`server/tool`, or a bare tool name for any server) |
| `not_called: execute_write` | the agent never called it |
| `max_turns: 8` | the agent finished within 8 turns |
| `max_tokens: 50000` | input plus output tokens stayed within the limit |
| `max_cost_usd: 0.50` | the reported cost stayed within the limit |
| `outcome: ./check-count.sh` | the command exits 0, run after the agent in the suite's folder with `SILK_WORKSPACE` set |
| `answer_contains: elastic kb cases` | the agent's final answer contains that text |
| `answer_contains_any: [_find, get-cases-find]` | the final answer contains at least one of the texts |
| `answer_matches: 'case-\d+'` | the final answer matches the .NET regular expression somewhere |
| `answer_length: {min: 50, max: 4000}` | the final answer is within the length bounds (characters; either bound may be left out) |
| `activated: skill` / `not_activated: skill` | the skill was (not) loaded; see [Skills](skills.md) |

The three text checks are case sensitive. To ignore case, write the long form: `answer_contains: {value: Security, case_sensitive:
false}`, `answer_contains_any: {values: [a, b], case_sensitive: false}` or `answer_matches: {pattern: '^from', case_sensitive: false}`.

Answer checks read the agent's **final answer** only (in a [conversation](conversations.md), the turn their `turn:` names), not its tool calls or earlier messages, so use them for what the agent said and
`called`/`outcome` for what it did. An agent that gave no final answer **fails** every answer check rather than passing unchecked. A
regular expression that takes more than two seconds to evaluate fails the check.

`outcome:` grades the end state rather than the path taken: did the file exist, did the index hold the document. Its result is
stored in the trial's `*.trial.json`, so `silk grade` can apply it again without rerunning the agent.

:::{warning}
Codex and Cursor report no turn count, so a `max_turns` check **fails** for them instead of passing unchecked. Only Claude reports
a cost, so `max_cost_usd` and `silk run --max-cost-usd` only count Claude's trials.
:::
