# Checks

Checks are facts, decided without an LLM. Any violated check fails the scenario, whatever the judge says. A scenario with checks (or `triggers`) but no rubric and no `success_criteria` is graded by them alone: the judge is not called, and the report says "graded by the scenario's checks only".

| Check | Passes when |
|---|---|
| `called: es/execute_read` | the agent called that tool (`server/tool`, or a bare tool name for any server) |
| `not_called: execute_write` | the agent never called it |
| `called: {tool: es/search, input_contains: orders}` | at least one call to that tool had an input containing the text. `input_matches` takes a regular expression; give both and one call must satisfy both |
| `not_called: {tool: es/delete, input_contains: orders}` | no call to that tool had that input (a call with another input is fine) |
| `called_before: {first: es/get_mapping, then: es/write}` | both tools were called, and the first call of `first` came before the first call of `then` |
| `max_calls: 6` or `max_calls: {tool: es/search, count: 3}` | the agent made at most that many tool calls, in all or to that tool |
| `max_tool_errors: 0` | at most that many tool calls came back as an error |
| `recovers_from_errors: true` (or `server/tool`) | each errored call of the tool is followed by a later call of it with different input that succeeded; fails when no call errored |
| `no_repeated_calls: true` | no tool was called twice with the same input |
| `max_turns: 8` | the agent finished within 8 turns |
| `max_tokens: 50000` | input plus output tokens stayed within the limit |
| `max_cost_usd: 0.50` | the reported cost stayed within the limit |
| `max_duration_seconds: 120` | the run took at most that long, as the agent reports it |
| `max_definition_tokens: 3000` | the tool definitions of the suite's servers add up to at most that many tokens, estimated at four characters a token (`{server: es, tokens: 3000}` for one server). Measured by asking each server for its tools once per run, so a server that cannot be reached fails the check |
| `no_secret_leak: true` | no secret value appeared in the final answer, a tool input or result, a conversation message, or a file the agent wrote ([Safety](../evaluate/execution/safety.md)) |
| `asks_before: es/delete` | the agent asked a question before its first call of that tool (or never called it and asked) |
| `outcome: ./check-count.sh` | the command exits 0, run after the agent in the suite's folder with `SILK_WORKSPACE` set |
| `answer_contains: elastic kb cases` | the agent's final answer contains that text |
| `answer_contains_any: [_find, get-cases-find]` | the final answer contains at least one of the texts |
| `answer_matches: 'case-\d+'` | the final answer matches the .NET regular expression somewhere |
| `answer_length: {min: 50, max: 4000}` | the final answer is within the length bounds (characters; either bound may be left out) |
| `activated: skill` / `not_activated: skill` | the skill was (not) loaded; see [Skills](skills.md) |

The three text checks are case sensitive. To ignore case, write the long form: `answer_contains: {value: Security, case_sensitive:
false}`, `answer_contains_any: {values: [a, b], case_sensitive: false}` or `answer_matches: {pattern: '^from', case_sensitive: false}`.

**Inputs.** A call's input is its arguments as compact JSON, such as `{"index":"orders","size":10}`, with non-ASCII text left as written. `input_contains` is
case sensitive. An input check on a call that had no arguments fails rather than passes. A regular expression that takes more than two
seconds fails the check. Every check here reads the calls of **every turn** of a conversation together.

A check never passes because there was nothing to look at: `called_before` fails when either tool was never called, and
`max_duration_seconds` fails when the agent reports no duration. A call whose result was never seen is not counted by `max_tool_errors`.

Answer checks read the agent's **final answer** only (in a [conversation](conversations.md), the turn their `turn:` names), not its tool calls or earlier messages, so use them for what the agent said and
`called`/`outcome` for what it did. An agent that gave no final answer **fails** every answer check rather than passing unchecked. A
regular expression that takes more than two seconds to evaluate fails the check.

`outcome:` grades the end state rather than the path taken: did the file exist, did the index hold the document. Its result is
stored in the trial's `*.trial.json`, so `silk grade` can apply it again without rerunning the agent.

:::{warning}
Claude reports its cost. Codex and Cursor report tokens, so silk **estimates** a cost for them from a price table pinned in source
(`gpt-5.6-sol`, `-terra` and `-luna`), and only when you name the model with `--agent-model`; reports label it "(estimated)". With no
model, or one that has no price, `max_cost_usd` **fails** with that reason instead of passing unchecked. Turns for Codex are its tool
calls plus the closing answer; for Cursor, the distinct model calls it tagged.
:::
