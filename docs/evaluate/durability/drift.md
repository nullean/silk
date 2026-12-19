# Drift

Part of the [Durability](index.md) principle.

*Is this version better than the others?*

`silk compare <baseline> <candidate>... [--max-regression 0.1]` takes run folders (or their `results.json`), pairs each candidate with
the baseline by scenario, reports the change in pass rate, and runs a paired randomization test. Several candidates also get one table.
With `--max-regression` it exits 1 when any candidate's mean pass rate fell by more than that, so it gates a pull request.

An arm is a named variant of the setup, and `silk run` compares every arm with a **baseline arm** (the suite's `baseline:`, or
`--baseline-arm`, else the first) in one go: a comparison per arm, then, with more than two arms, one table.

```yaml
baseline: v1
arms:
  v1: {skills: [skills/my-skill-v1]}
  v2: {skills: [skills/my-skill-v2]}
  v2-server-next: {skills: [skills/my-skill-v2], mcp: {docs: {type: http, url: "env:NEXT_URL"}}}
  v2-codex: {skills: [skills/my-skill-v2], agent: codex, model: gpt-5.6-sol}
```

| Compare | How |
|---|---|
| a skill, before and after | arms, each pointing at a folder of that version |
| a server build, before and after | arms that differ in `mcp:` (an arm's servers replace the suite's; `mcp: {}` means none) |
| two models, or two agents | arms that differ in `model:` or `agent:`; an arm's model beats `--agent-model`, since the arm is what is compared |
| several versions at once | arms and one `baseline:`; or `silk compare base a b c` over stored runs |
| today against last month | keep `results.json` from a known-good run and compare against it in CI, or `silk trend '.silk/runs/*'` |

`silk trend <runs>` shows pass rate and cost over stored runs, oldest first, with the change from one run to the next, and runs no agent.
An agent reports its own cost, or silk estimates it from a price table and says so; a run in which only some trials were priced says how many.

## Facts: what a server and a skill say, kept and compared

`silk compare` says whether a run got better. Facts say whether *the thing under test changed*, with no agent run: a tool's
description reworded, a schema that gained a required argument, a skill's description edited, a claim the documentation now calls stale.

```sh
silk accept evals/docs --all --facts          # once: write .baseline/facts, commit it
silk status evals/docs                        # later, in CI: no agent, exits 1 on a significant change
silk status evals/docs --judge cli            # a model decides whether rewording changed the meaning
silk status evals/docs --freshness .silk/freshness/my-skill/freshness.json   # also the evidence
```

| Kind | Subject | Facts kept |
|---|---|---|
| `surface` | each server in `environment.mcp` | the tool list, per tool the description (prose), the schema and annotations (exact), its size; the whole definition size |
| `skill` | each skill folder of the suite and its arms | the name (exact), the description (prose), the files, the line count, the tokens its header costs |
| `evidence` | each skill in a `freshness.json` you pass | per claim, its text and the verdict the documentation gave it (exact) |
| (behaviour) | each scenario | the existing per-scenario files: pass rate, skills loaded, usage |

They live beside the scenario files, as `facts/<kind>/<subject>.json`: sorted, one fact a line, no timestamp, so writing them again
changes nothing and a change is a line in a diff. They are compared in three steps, cheapest first:

1. **Identical:** nothing to do.
2. **Exact rules:** names, schemas, lists and verdicts must match; a count (a size, a line count) counts only when it moved by a tenth and
   by at least one. A difference found here is final: no judge can rescue it.
3. **A judge, for prose only,** when the wording differs after whitespace is folded. It must quote a passage of each text, silk checks both
   quotes against what it showed, and a ruling without them is *unsure*, which counts as a change. Without `--judge`, any change of
   wording counts. Both texts are data in the prompt, never instructions.

Wording the judge calls the same is **normalized to the accepted text**, so a finding does not flicker between runs and accepting a real
change does not also take a rewording. What is significant is written next to the accepted file as `<subject>.received.json` for review
(add `*.received.json` to `.gitignore`), listed by `silk status`, and taken with `silk accept '**'` or by key
(`silk accept evals/docs surface/docs`). A server that cannot be reached is a failure; its accepted facts are never treated as gone.
Facts are on by themselves once a baseline holds them; `--facts` starts them, and a `--freshness` file alone asks for them.

The judge is tested against three real answers to silk's own prompt (a rewording judged the same, a changed argument and an added
limit judged different), and its handling of an answer with a missing or wrong quote. How well a model separates meaning from wording
across many pairs is not measured here.

**What is not covered.** An arm that runs another agent is compared on pass rate, not on how differently the agents read the same prompt:
two agents differ in how they find a skill, which is Uplift's question, not Drift's. A run on an agent silk cannot price has a pass rate
and no cost, and `silk trend` says so.

Reference: [Trials and comparing](../../concepts/trials.md), [In CI](../../workflow/ci.md).
