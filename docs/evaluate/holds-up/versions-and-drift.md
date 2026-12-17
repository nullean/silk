# Versions and drift

Axis 11 of 11, under [Does it hold up?](index.md).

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

**What is missing.** A suite with more than two arms runs every arm but compares only the first two. `silk compare` takes exactly
two runs. There is no single table of several versions against a baseline, no one-command agent matrix, and no checked-in
baseline of facts to drift against. Two skill versions that share a folder name have not been tried as arms. All on the
[roadmap](../../reference/roadmap.md).

Reference: [Trials and comparing](../../concepts/trials.md), [In CI](../../workflow/ci.md).
