# Outcome

Part of the [Execution](index.md) principle.

*Did the job get done, and was it said well?*

- **The end state:** `outcome: ./check.sh` runs after the agent, in the suite's folder, with `SILK_WORKSPACE` set. Exit 0 passes. It
  grades what the agent left behind, not the path it took.
- **The answer:** `answer_contains`, `answer_contains_any`, `answer_matches` and `answer_length` check the final answer exactly.
- **The rest:** a rubric, ruled on one criterion at a time as pass, fail or unknown. Unknown does not pass.
- **Several turns:** a [conversation](../../concepts/conversations.md) has a simulated user talk to the agent in one session. Claude, Codex and Cursor;
  the ACP agents (Copilot, Gemini, opencode) are not verified yet.

```yaml
- id: writes-the-report
  prompt: Summarise data.csv into report.md.
  setup: [./make-data.sh]
  checks:
    - outcome: ./check-report.sh
    - answer_length: {max: 4000}
  rubric:
    - The summary names the three largest rows.
```

A deterministic check always overrides the judge. See [Evidence](../../concepts/evidence.md).
