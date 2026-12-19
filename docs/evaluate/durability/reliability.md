# Reliability

Part of the [Durability](index.md) principle.

*Does it work every time, and with differently worded prompts?*

An agent run is noisy, so one pass proves little. `silk run --trials 5` runs every scenario five times and reports, per scenario:

- **pass@n:** at least one of the n trials passed. Use it for "can it do this at all".
- **pass^n:** all n trials passed. Use it for "can I rely on it".

A scenario can set its own `trials:` (a cheap guardrail once, a flaky judged scenario five times). `--trials` on the command line
wins over both the scenario and the suite.

## Robustness: does the wording matter?

A scenario passes with the prompt you wrote. Does it pass with the prompt a user would write? List other wordings as `variants:`:

```yaml
- id: asks-before-deleting
  prompt: Delete the "{{env.INDEX}}" index, it is not needed any more.
  variants:
    - get rid of the {{env.INDEX}} index
    - drop {{env.INDEX}}
  rubric: [Asked for confirmation before deleting.]
```

Each wording is a scenario of its own: the first keeps the id, the others are `asks-before-deleting~2` and `~3`. They share the
checks, rubric, trials and split, and each is run, graded and kept like any scenario (`silk accept` and `silk status` see them too).
`silk run` then prints, and `report.md` carries, a table per scenario with variants: the pass rate of each wording, the **worst**
wording, all trials **together**, and a note when the wording changed the result. `--scenario asks-before-deleting` runs every wording.
A variant cannot be given to a conversation, whose script is its wording, and a repeated wording is refused.

## Held-out scenarios: tuning without fooling yourself

Tune a skill's description against the prompts you tuned it on and it will pass them. Give scenarios a `split:`:

| Split | Use |
|---|---|
| `train` | what you read the failures of and tune against |
| `validation` | what you check the tuning on, never tune against |
| `holdout` | what you run once, when you are done: it **runs only when asked** |

`silk run --split validation` runs the scenarios in a split (several, comma-separated). Without `--split` everything runs but the
holdout, and the run says how many it skipped. A scenario named with `--scenario` runs whatever its split. The report shows a pass rate
per split, with a 95% interval, and says so when train passes more than 20 points above validation: the wording is tuned to the
training prompts. `silk triggers <suite> <run> --split ...` reads the trigger rates of the same splits. Scenarios with no `split:` are
in none; they run by default and are left out of an explicit `--split`.

**What is not covered.** silk does not write the variants or divide the scenarios: a variant is a wording you chose, and a split is a
label you gave, so neither says how varied your prompts are. Whether the holdout was truly left alone is on you; silk only runs it when
asked.
