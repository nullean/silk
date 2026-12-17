# Selection in a bundle

Axis 3 of 11, under [Is it found?](index.md).

*Is the skill still found when it ships next to forty others?*

A skill that loads every time on its own can be drowned in a bundle. The agent sees every skill's name and description, and a
neighbour with a broader description can take the prompt. A bundle such as a team's whole skills repository makes that the normal
case, so a skill is not proven until it has been tried among the skills it ships with.

**Supported.** `skills:` names the skill under test, and `bundle:` lists the neighbours and the sizes to try. silk makes an arm `alone`
and an arm `bundle-N` for each size, and runs the same prompts in each:

```yaml
skills: [skills/esql]                 # the skill under test
bundle:
  pool: [skills/ingest, skills/security, skills/observability, skills/fleet]   # the neighbours, in this order
  sizes: [3, 5]                       # total skills, the skill under test included
scenarios:
  - id: asks-for-esql
    prompt: Write a query that counts orders per customer.
    triggers: esql
  - id: asks-about-ingest
    prompt: How do I set up an ingest pipeline?
    triggers: none                    # a neighbour's job, not this skill's
```

`silk run` runs every arm into its own folder, then `silk triggers <suite> <run>` reports each one and a table by bundle:

```text
by bundle:
  arm           skills  trigger rate      false-trigger rate   descriptions
  alone         1       100% (1/1)        0% (0/1)             about 10 tokens
  bundle-3      3       0% (0/1)          0% (0/1)             about 30 tokens
```

That table is from a scripted run (a fake agent that drops the skill at three skills), so it shows the format and not a real
agent's behaviour. Per arm, the same report names who took each prompt:

```text
who took each prompt:
  esql  loaded for 0/1 (0%) of its prompts; taken by ingest (1)
```

**How to read it.** A trigger rate that is high alone and falls as the bundle grows means the skill is being drowned. The line
below the arm names the neighbour that took the prompt: that is the description to narrow, or yours to sharpen. A false-trigger rate
that rises means this skill takes prompts that belong to others. List more than one skill in `skills:` to get a rate for each within
the same bundle. The descriptions column is an estimate (four characters a token over each skill's name and description), there to
show that the cost grows with the bundle; agents list skills in their own ways. The command exits 1 if any arm misses.

**Things to know.**

- `skills:` and the pool take one folder per skill, with no glob, so a bundle of forty is forty lines.
- The pool is taken in the order listed, not sampled, so two runs of one suite differ only because of the skill. Put the likeliest
  competitors first if you want the early sizes to be the hard ones.
- A suite has `arms:` or `bundle:`, not both.

**Not yet:** `silk run` compares only the first two arms (`alone` and the smallest bundle), so the others are read from the
`silk triggers` table; more than two arms in one comparison is on the [versions and drift](../holds-up/versions-and-drift.md) page.

**Not verified.** No run against a real agent and a bundle of real size yet. The numbers above are from a scripted agent; whether a
real agent drops a skill at 20 or at 40 is a measurement this page does not claim.

Reference: [Skills](../../concepts/skills.md), [`silk triggers`](../../reference/commands.md#triggers).
