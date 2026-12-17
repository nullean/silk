# Is it found?

Before a tool or a skill can help, the agent has to reach for it. Two axes.

## Well-formed

Axis 1.

*Is the server, schema or skill valid before any agent runs?*

**Not yet.** silk starts the agent with your server and fails the trial when the server does not connect ("MCP server 'es' did not
connect"). Nothing inspects tool names, schemas or a skill's structure on their own. See the [roadmap](../reference/roadmap.md).

## Selection and activation

Axis 2.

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

The near-miss prompts are the ones worth having: a neighbouring product, a different task in the same area. `silk draft <skill>`
proposes both kinds from a skill's `SKILL.md`, for a person to review.

**How to read it.** A low trigger rate means the skill's description does not match how people ask. A high false-trigger rate means
it matches too much. Run several [trials](holds-up.md): one load proves little.

**Where it does not run.** A suite with skills **fails** on Gemini and opencode, which have no verified skills folder, instead of
running without the skill. There is no train and validation split for tuning a description yet.

Reference: [Checks](../concepts/checks.md), [Skills](../concepts/skills.md), [`silk triggers`](../reference/commands.md#triggers),
[`silk draft`](../reference/commands.md#draft).
