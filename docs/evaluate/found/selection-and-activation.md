# Selection and activation

Axis 2 of 11, under [Is it found?](index.md).

*Does the agent pick your tool or load your skill when it should, and stay out when it should not?*

**For an MCP server (selection).** The agent sees the servers the suite lists and only those. silk records every call as
`server/tool` (Claude Code reports `mcp__es__execute_read`; silk splits it), so a check never depends on a prefix.

```yaml
environment:
  mcp:
    es: {type: http, url: "env:MCP_URL"}
scenarios:
  - id: counts-documents
    prompt: How many documents are in the "orders" index?
    checks:
      - called: es/execute_read      # the right tool
      - not_called: execute_write    # and never this one
```

**For a skill (activation).** `triggers:` names the skill a prompt should load, or `none` for a prompt it must not load for.
silk reads the load from the transcript: Claude's `Skill` call, Copilot's `Using skill: <name>` line, a read of `<name>/SKILL.md`
for Codex and Cursor.

```yaml
skills: [skills/silk-canary]
scenarios:
  - id: asks-for-the-canary
    prompt: What is the silk canary word? If you have a skill about it, use it.
    triggers: silk-canary
  - id: unrelated-question
    prompt: What is 2 + 2?
    triggers: none
```

`silk triggers <suite> <run>` reads a saved run and reports the two rates. It exits 1 on a miss or a false trigger:

```text
asks-for-the-canary t1   ok   expected silk-canary; activated silk-canary
unrelated-question t1    ok   expected none; activated (none)

trigger rate:       100% (3/3)
false-trigger rate: 0% (0/3)
```

With more than one skill in the suite, the report also says **who took each prompt**. This is the block for a skill that is being
drowned. It comes from a scripted run (a fake agent that always loads `ingest`), so it shows the format and not a real agent's habits:

```text
who took each prompt:
  esql    loaded for 0/1 (0%) of its prompts; taken by ingest (1)
  ingest  loaded for 1/1 (100%) of its prompts; loaded for 1 prompt(s) meant for others
```

`esql` lost its prompt to `ingest`, so `ingest`'s description is the one to narrow or `esql`'s the one to sharpen.

To try a skill among others, add `bundle:`; the sweep and its table are in [Skills](../../concepts/skills.md).

The near-miss prompts are the ones worth having: a neighbouring product, a different task in the same area. `silk draft <skill>`
proposes both kinds from a skill's `SKILL.md`, for a person to review.

**How to read it.** A low trigger rate means the skill's description does not match how people ask. A high false-trigger rate means
it matches too much. Run several [trials](../holds-up/reliability-and-robustness.md): one load proves little.

**Where it does not run.** A suite with skills **fails** on Gemini and opencode, which have no verified skills folder, instead of
running without the skill. There is no train and validation split for tuning a description yet.

Reference: [Checks](../../concepts/checks.md), [Skills](../../concepts/skills.md), [`silk triggers`](../../reference/commands.md#triggers),
[`silk draft`](../../reference/commands.md#draft).
