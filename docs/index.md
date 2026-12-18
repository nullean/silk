# silk

**A lightweight CLI for agentic evals.**

silk drives a real agent CLI (Claude Code, Codex, Cursor, Copilot) against scenarios you write in YAML, records what the agent
did, and grades it. Some checks are facts: it called this tool, it never called that one, it finished within eight turns. The
rest is judged by an LLM against a rubric you wrote. A failed fact always beats a kind judge. It runs on your laptop and in CI,
as one native binary, with no server and no service to sign up for.

silk checks a skill or an MCP server against four quality control principles. Each has axes, and each axis is a question:

| Principle | What silk checks |
|---|---|
| **Discovery** (is it found?) | The agent picks your tool or loads your skill when it should, and stays out when it should not. |
| **Execution** (is it used right?) | The job got done: a command inspects the end state, a rubric covers the rest. It never called the tool it must not. |
| **Value** (does it pay off?) | The agent does better with it than without it. What the skill says still matches the documentation. It stays within a budget. |
| **Durability** (does it hold up?) | It works on every run, not only the lucky one. A new version, agent or model is better, not only different. |

Every verdict has a source you can name: a [fact silk recorded](concepts/evidence.md), a command it ran, or a quote it checked.
[What silk evaluates](evaluate/index.md) lists the eleven axes, with a glossary and says what each one rests on.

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
- **Lints before it runs.** `silk lint` checks a skill's frontmatter and files and a server's tool names, schemas and definition size with no agent. See
  [Form](evaluate/discovery/form.md).
- **Checks a skill is still true.** `silk freshness` compares what a skill says with the current documentation and shows the
  sentence that proves a claim stale. See [Docs freshness](evaluate/value/truth.md).
- **Repeats and compares.** Run each scenario several times for pass@n and pass^n, then compare two runs with a paired
  randomization test. See [Trials and comparing](concepts/trials.md).
- **Runs in a container.** Optionally, so the agent's files and network stay out of your machine. See
  [Sandbox](workflow/sandbox.md).

## Where to start

| If you want to | Read |
|---|---|
| see it work in a minute | [Getting started](getting-started/index.md) |
| see what silk can evaluate | [What silk evaluates](evaluate/index.md) |
| understand the pieces | [Concepts](concepts/index.md) |
| gate a pull request | [In CI](workflow/ci.md) |
| look up a command or an option | [Reference](reference/index.md) |

:::{note}
silk is pre-release. Install it with `brew install nullean/tap/silk`, `npm install -g @nullean/silk` or `dotnet tool install -g Nullean.Silk.Cli`. See [Getting started](getting-started/index.md).
:::
