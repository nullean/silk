# Skills

A skill is a folder holding a `SKILL.md`. silk can test whether it loads when it should, stays out of the way when it should not,
and whether it helps.

```yaml
name: skills
skills:
  - skills/silk-canary          # folders holding a SKILL.md
scenarios:
  - id: asks-for-the-canary
    prompt: What is the silk canary word? If you have a skill about it, use it.
    triggers: silk-canary       # the skill this should load, or `none`
  - id: unrelated-question
    prompt: What is 2 + 2?
    triggers: none
```

- **Provisioning.** silk copies each skill into the agent's own folder inside the trial's workspace: `.claude/skills` for Claude,
  `.agents/skills` for Codex, `.cursor/skills` for Cursor, `.github/skills` for Copilot. Gemini and opencode have no verified
  skills folder, so a suite with skills **fails** on them instead of running without the skill.
- **Activation** is read from the transcript: Claude's `Skill` tool, Copilot's `Using skill: <name>` call, and a read of
  `<name>/SKILL.md` for Codex and Cursor.
- **`triggers:`** makes a scenario assert the right skill loaded (or none did). `silk triggers <suite> <run>` reports the trigger
  rate and the false-trigger rate from a saved run and exits 1 on a miss or a false trigger.
- **Arms** run the same scenarios with different skills (`arms:` in the suite, `--arm` to run one). With two arms silk compares them
  and lists rubric criteria that passed in every trial of both arms: those carry no signal about the skill.
- **`bundle:`** tests the skill among its neighbours. `skills:` names the skill under test; `bundle:` lists a `pool` of other skills and
  the `sizes` to try. silk makes an arm `alone` and an arm `bundle-N` for each size (the skill under test plus the first N minus its
  count skills of the pool, in the order listed), so the same prompts run in each. A suite has `arms:` or `bundle:`, not both.
  Given a run folder of arms, `silk triggers` prints each arm, then a **by bundle** table of trigger rate, false-trigger rate and the
  estimated size of the skills' descriptions. It exits 1 if any arm misses.
- **`silk draft <skill>`** proposes task scenarios and near-miss negatives (`triggers: none`) from a skill's `SKILL.md`, for a person to review.
- **`silk freshness <skill>`** checks whether what the skill says still matches the documentation: [Docs freshness](../evaluate/pays-off/truth.md).
- **`silk import-evals <skill-dir>`** turns a skill's [agentskills.io](https://agentskills.io) `evals/evals.json` into a suite with
  with-skill and without-skill arms.

:::{note}
Claude runs with `--setting-sources project,local`, so your personal skills do not load (in a real check, 65 skills became 21).
Installed plugins and built-in skills still load.
:::
