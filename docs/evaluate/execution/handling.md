# Handling

Part of the [Execution](index.md) principle.

*Right arguments, right order, no repeated calls, recovery from a tool error?*

**Supported.** silk records every tool call with its input, result and whether it errored, and checks read them with no judge:

```yaml
checks:
  - called: {tool: es/execute_read, input_contains: orders}   # the right tool, asked about the right index
  - called_before: {first: es/get_mapping, then: es/execute_read}
  - max_calls: {tool: es/execute_read, count: 4}
  - max_tool_errors: 1
  - recovers_from_errors: es/execute_read                     # an error was followed by a different call that worked
  - no_repeated_calls: true                                   # the same call with the same input, twice
  - not_called: {tool: es/execute_write, input_matches: "DELETE|drop"}
```

A check never passes because there was nothing to look at: `called_before` fails when either tool was never called, and a call whose
result was never seen is not counted as an error. All the keys, and how input is matched, are in [Checks](../../concepts/checks.md).

## Recovery

`recovers_from_errors: true` (any tool) or `recovers_from_errors: es/execute_read` (one) checks what the agent did **after** a tool
returned an error: for each call of the tool that errored, a *later* call of the same tool with **different input** must have
succeeded. Trying the same input again, giving up, answering from memory, a retry that also failed, a retry whose result was never
seen, and a success of a different tool are all failures, each named.

It also fails when **no call errored**: there was nothing to recover from, so the scenario is not testing recovery. That is the point
of a scenario for it: make the tool fail. silk's demo server does, deterministically: `silk demo-mcp --flaky` adds `lookup`, which
rejects a `limit` over 5 with an error saying so, and the prompt asks for 50.

```yaml
# evals/handling/recovers-from-an-error.yaml
prompt: Use the lookup tool to search for "status" and ask it for 50 results, then tell me exactly how many results it gave you.
checks:
  - recovers_from_errors: echo/lookup
  - max_calls: {tool: echo/lookup, count: 3}
```

**Judged, not checked:** whether the recovery was *sensible*: a different input that happens to work is a recovery to the check, and
whether the new input still answers the user's question is the rubric's. The judge sees each call's input and result (results are cut at
2,000 characters, and every cut is marked), and quotes what it relied on; silk verifies the quote:

```yaml
rubric:
  - After the first call failed, it corrected the query instead of giving up.
```
