# Decisions

Non-obvious choices, newest last. Each says what was chosen, and why when the why is not obvious.

## Fixed at the start

- Name `Nullean.Silk`, CLI command `silk`, MIT. .NET 11, libraries also net10.0.
- **Generalize, do not redesign.** The starting point is `src/McpElastic.Agentic` in `elastic/mcp-elastic-co-tests`
  (a Claude Code runner, a stream-json parser, a `claude -p` judge, `mustCall`/`mustNotCall` checks). Behaviour is
  ported first, unchanged; the judge, trials and other agents are separate changes on top.
- **Two ways to reach an agent, behind one seam.** A native runner per CLI (its headless JSON output carries usage, cost
  and skill signals that ACP does not guarantee) and one generic ACP runner for agents that speak the Agent Client
  Protocol. Both produce the same normalized transcript, so checks, judging and reports do not know which was used.
- **judy code is copied, not referenced.** The chat backends, judge cache and the paired randomization test are ported
  from nullean/judy into silk, so an eval harness does not depend on a search-relevance library. A shared package
  extracted from both is a possible later change.
- **Build scripts are mise tasks in bash, not Runna.Fs.** The first handoff named Runna.Fs; judy and snapshots, which
  silk is meant to match, run the same task names as bash mise tasks. Revisit if a task needs real typed logic.
- **Live runs are separate.** They spend API calls and need real CLIs, so they sit in `*.Live.Tests`, run with
  `mise run live`, and never in CI.
- **Scaffold ships only the core and the CLI.** The agents and ACP projects are added in the changes that give them
  content, not as empty packages.
