# Selection in a bundle

Axis 3 of 11, under [Is it found?](index.md).

*Is the skill still found when it ships next to forty others?*

A skill that loads every time on its own can be drowned in a bundle. The agent sees every skill's name and description, and a
neighbour with a broader description can take the prompt. A bundle such as a team's whole skills repository makes that the normal
case, so a skill is not proven until it has been tried among the skills it ships with.

**Partial.** silk can run this today with parts it already has: put the whole bundle in `skills:`, and `triggers:` names the skill
each prompt should load. Two [arms](../pays-off/uplift.md) then put the skill alone against the bundle, on the same scenarios:

```yaml
arms:
  alone:  {skills: [skills/esql]}
  bundle: {skills: [skills/esql, skills/ingest, skills/security, skills/observability]}   # list every skill the bundle ships
scenarios:
  - id: asks-for-esql
    prompt: Write a query that counts orders per customer.
    triggers: esql
  - id: asks-about-ingest
    prompt: How do I set up an ingest pipeline?
    triggers: none                    # a neighbour's job, not this skill's
```

`silk run` compares the arms, and `silk triggers <suite> <run>` reads a saved run. For each prompt it prints what was expected and
which skills the agent loaded (the format is shown under [selection and activation](selection-and-activation.md)). `skills:` takes
one folder per skill: there is no glob, so a bundle of forty is forty lines.

**How to read it.** A trigger rate that is high alone and low in the bundle means the skill is being drowned: the line shows which
neighbour took the prompt, and that is the description to narrow or the one to rename. The false-trigger rate rising in the bundle
means this skill is taking prompts that belong to others.

**Not yet:**

- a summary of who took which prompt (today you read the per-trial lines);
- the same check for every skill in the bundle in one run, with each skill's rate;
- bundle size as a variable (the rate at 5, 20 and 40 skills), and the context the bundle's descriptions cost;
- more than two arms compared in one table (see [versions and drift](../holds-up/versions-and-drift.md)).

Reference: [Skills](../../concepts/skills.md), [`silk triggers`](../../reference/commands.md#triggers).

**Not verified.** The recipe uses only parts that are tested separately. It has not been run against a bundle of this size, so the
cost and the trigger rates at that scale are unmeasured.
