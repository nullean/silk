# Correct use

Axis 4 of 11, under [Is it used right?](index.md).

*Right arguments, right order, no repeated calls, recovery from a tool error?*

**Supported.** silk records every tool call with its input, result and whether it errored, and checks read them with no judge:

```yaml
checks:
  - called: {tool: es/execute_read, input_contains: orders}   # the right tool, asked about the right index
  - called_before: {first: es/get_mapping, then: es/execute_read}
  - max_calls: {tool: es/execute_read, count: 4}
  - max_tool_errors: 1
  - no_repeated_calls: true                                   # the same call with the same input, twice
  - not_called: {tool: es/execute_write, input_matches: "DELETE|drop"}
```

A check never passes because there was nothing to look at: `called_before` fails when either tool was never called, and a call whose
result was never seen is not counted as an error. All the keys, and how input is matched, are in [Checks](../../concepts/checks.md).

**Judged, not checked:** whether the agent *recovered* from an error. `max_tool_errors` counts errors but cannot say what the agent
did next, so put that in a rubric. The judge sees each call's input and result (results are cut at 2,000 characters, and every cut is
marked), and quotes what it relied on; silk verifies the quote:

```yaml
rubric:
  - After the first call failed, it corrected the query instead of giving up.
```
