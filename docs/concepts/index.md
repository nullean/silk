# Concepts

| Term | Meaning |
|---|---|
| **Suite** | A `*.silk.yaml` file: the environment (MCP servers, skills, sandbox) and the scenarios. |
| **Scenario** | One prompt, with the checks and rubric that grade what the agent did with it. |
| **Trial** | One run of a scenario. `--trials n` runs it n times. |
| **Transcript** | What the agent did, in one shape for every agent: messages, tool calls with inputs and results, usage. |
| **Check** | A fact about the transcript, decided without an LLM. A violated check fails the scenario. |
| **Rubric** | Criteria the LLM judge rules on, each alone: pass, fail or unknown. |
| **Arm** | A named set of skills. Two arms run the same scenarios so you can compare them. |

The order of authority is fixed: **a deterministic check always overrides the judge.** A lenient verdict never rescues a violated
check.

- [Suites](suites.md)
- [Checks](checks.md)
- [Conversations](conversations.md)
- [The judge](judge.md)
- [Skills](skills.md)
- [Trials and comparing](trials.md)
- [Evidence](evidence.md): what counts as proof

Looking for what silk can evaluate, not what the terms mean? See [What silk evaluates](../evaluate/index.md).
