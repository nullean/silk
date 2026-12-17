# Reliability and robustness

Axis 10 of 11, under [Does it hold up?](index.md).

*Does it work every time, and with differently worded prompts?*

An agent run is noisy, so one pass proves little. `silk run --trials 5` runs every scenario five times and reports, per scenario:

- **pass@n:** at least one of the n trials passed. Use it for "can it do this at all".
- **pass^n:** all n trials passed. Use it for "can I rely on it".

A scenario can set its own `trials:` (a cheap guardrail once, a flaky judged scenario five times). `--trials` on the command line
wins over both the scenario and the suite.

**Reliability: supported.** **Robustness: not yet.** There are no prompt variants per scenario, no held-out set, and no
train and validation split. Today, write the variants as separate scenarios.
