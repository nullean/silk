# Correct use

Axis 3 of 10, under [Is it used right?](index.md).

*Right arguments, right order, no repeated calls, recovery from a tool error?*

**Partial.** silk records every tool call with its input, result and whether it errored, so the facts are there. Today a check can
say a tool was called or never called, and cap the turns. Whether it was called **with the right arguments**, in the right order,
or recovered from an error is judged from the transcript against a rubric:

```yaml
rubric:
  - Queried the "orders" index, not another one.
  - After the first call failed, it corrected the query instead of giving up.
```

The judge sees each call's input and result (results are cut at 2,000 characters, and every cut is marked), and quotes what it
relied on; silk verifies the quote. Argument, order and error checks that need no judge are on the [roadmap](../../reference/roadmap.md).
