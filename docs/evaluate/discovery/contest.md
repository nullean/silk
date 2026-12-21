# Contest

Part of the [Discovery](index.md) principle.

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
- `silk run` compares every arm with the first (or `baseline:`), in one table; `silk triggers` gives the trigger rates per arm.

**A real bundle.** One run against the 19 skills of Anthropic's public skills repository (`github.com/anthropics/skills`, commit `c82f95b`), cloned
outside this repository and not committed. Skills under test: `pdf`, `xlsx` and `mcp-builder`; the other 16 as neighbours, with `docx` and `pptx` first
as the likeliest competitors; sizes 6, 12 and 19. Four prompts (one per skill, and a weather question that belongs to none), three trials each, Claude Code on
haiku, one run, 48 trials, about $0.26 of agent cost plus the judge:

```text
  arm           skills  trigger rate      false-trigger rate   descriptions
  alone         3       100% (9/9)        0% (0/3)             about 422 tokens
  bundle-6      6       100% (9/9)        0% (0/3)             about 930 tokens
  bundle-12     12      89% (8/9)         0% (0/3)             about 1550 tokens
  bundle-19     19      67% (6/9)         0% (0/3)             about 2415 tokens
```

The skill was drowned as the bundle grew: `pdf` loaded for 3/3 prompts alone and 1/3 at 19 skills, `xlsx` for 3/3 and 2/3, `mcp-builder` held at 3/3. In the
misses no neighbour took the prompt; **no skill loaded at all**, and the agent went on without one. So the loss here was a skill not being chosen,
not a rival being chosen. `silk run` compared every arm with `alone` (pass rate 100%, 100%, 92%, 75%); with four scenarios the paired test cannot reach
significance (p = 0.5 at 19), so read the per-prompt changes. Three trials a prompt is a sample, not a rate: the 67% is six of nine.
Not measured: another agent, another model, a different order of the pool, or more than one run.

**Things to know about the run.** The prompts name files that do not exist, so the agent searched for them and said so; activation is what is measured, and the
rubric only asks that the agent engaged. The judge's quote check flagged two of those quotes as not found in the transcript and the verdict stood, because
the check is on activation.

Reference: [Skills](../../concepts/skills.md), [`silk triggers`](../../reference/commands.md#triggers).
