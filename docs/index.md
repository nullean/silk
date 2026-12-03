# silk

**A lightweight CLI for agentic evals.**

silk drives a real agent CLI (Claude Code, Codex, Cursor, Copilot) against scenarios you write in YAML, records what the agent
did, and grades it. Some checks are facts: it called this tool, it never called that one, it finished within eight turns. The
rest is judged by an LLM against a rubric you wrote. A failed fact always beats a kind judge. It runs on your laptop and in CI,
as one native binary, with no server and no service to sign up for.

You can evaluate:

- **MCP servers:** does the agent pick the right tool, never the wrong one, within a budget?
- **Agent skills:** does the skill load when it should, stay quiet when it should not, and help?
- **Agent behaviour and tasks:** did the agent get the job done? A command inspects the end state it left behind.
- **Agents and versions:** run one suite twice, with different agents, prompts, servers or skills, and compare the runs.

```text
=== uses-the-tool ===
  running claude...
  tool calls: ToolSearch, echo/shout
  grading...
  PASS: The agent called echo/shout with text "silk" ... reported the result as `SILK`.
=== skips-the-tool ===
  running claude...
  tool calls: (none)
  grading...
  PASS: The agent made no tool calls and its final answer was '2 + 2 = 4.'
2/2 passed. Report: .silk/runs/20261202-170000/report.md
```

That is a real run of the example suite, against silk's own demo MCP server. New terms? See [Concepts](concepts/index.md).

## What it does

- **Drives the real agent.** Not a simulation: the agent CLI you ship against, with only the MCP servers and skills the suite
  names. See [Suites](concepts/suites.md).
- **Checks facts.** Tool called or never called, turn, token and cost limits, and `outcome:` commands that inspect the end
  state. See [Checks](concepts/checks.md).
- **Judges with a rubric.** Each criterion is ruled on alone as pass, fail or unknown, with a quote from the transcript that silk
  verifies. See [The judge](concepts/judge.md).
- **Tests skills.** Does the skill trigger when it should, stay quiet when it should not, and does it help? See
  [Skills](concepts/skills.md).
- **Repeats and compares.** Run each scenario several times for pass@n and pass^n, then compare two runs with a paired
  randomization test. See [Trials and comparing](concepts/trials.md).
- **Runs in a container.** Optionally, so the agent's files and network stay out of your machine. See
  [Sandbox](workflow/sandbox.md).

## Where to start

| If you want to | Read |
|---|---|
| see it work in a minute | [Getting started](getting-started/index.md) |
| understand the pieces | [Concepts](concepts/index.md) |
| gate a pull request | [In CI](workflow/ci.md) |
| look up a command or an option | [Reference](reference/index.md) |

:::{note}
silk is pre-release: `0.2.0` is on nuget.org (`dotnet tool install -g Nullean.Silk.Cli`). See [Getting started](getting-started/index.md).
:::
