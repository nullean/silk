# Drift

Part of the [Durability](index.md) principle.

*Is this version better than the others?*

`silk compare <baseline> <candidate> [--max-regression 0.1]` takes two run folders (or their `results.json`), pairs them by
scenario, reports the change in pass rate, and runs a paired randomization test. With `--max-regression` it exits 1 when the
candidate's mean pass rate fell by more than that, so it gates a pull request.

| Compare | How |
|---|---|
| a skill, before and after | two arms, each pointing at a folder of that version |
| a server build, before and after | two suites that differ in `environment.mcp`; run each, then `silk compare` the two folders |
| two agents, or two models | `silk run --agent claude`, then `--agent codex` (or `--agent-model`), then `silk compare` |
| today against last month | keep `results.json` from a known-good run and compare against it in CI |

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

**What is missing.** A suite with more than two arms runs every arm but compares only the first two. `silk compare` takes exactly
two runs. There is no single table of several versions against a baseline, no arms that vary the server, model or agent, and no trend
over stored runs. All on the [roadmap](../../reference/roadmap.md).

Reference: [Trials and comparing](../../concepts/trials.md), [In CI](../../workflow/ci.md).
