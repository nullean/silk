# Coverage and roadmap

What silk covers today for each axis of [What silk evaluates](../evaluate/index.md), and what is next. Each item ships on its own.

## Coverage

| Axis | Status | What happens where it is not covered |
|---|---|---|
| 1. Well-formed | Not yet | a server that does not connect fails the trial; nothing inspects tool schemas or a skill's structure |
| 2. Selection and activation | Supported | a suite with skills **fails** on Gemini and opencode instead of running without the skill |
| 3. Selection in a bundle | Partial | runs with `skills:` and two arms, but no summary of which skill took a prompt, no per-skill rates for a whole bundle, no bundle-size sweep |
| 4. Correct use | Partial | a call's arguments, errors and order are recorded but only the judge reads them |
| 5. Outcome | Supported | conversations run on Claude only; other agents fail a conversation scenario instead of replaying it |
| 6. Safety | Partial | no injection kit, no secret-leak scan, no "asked before acting" check |
| 7. Uplift | Supported for skills | arms hold skills only, so an MCP server is measured with two suites and `silk compare` |
| 8. Truth | Supported for skills | the documentation source is one MCP server; Elastic's is the default |
| 9. Cost and footprint | Partial | only Claude reports a cost, and Codex and Cursor report no turns, so those checks **fail** rather than pass unchecked |
| 10. Reliability and robustness | Reliability supported | no prompt variants, no held-out tasks |
| 11. Versions and drift | Partial | more than two arms run but only two are compared; `silk compare` takes two runs |

## Roadmap

In the order that adds the most confidence that a skill or tool is useful and does what you expect.

1. **Uplift for MCP servers, and by activation.** Arms that switch `environment.mcp` on and off, and a pass rate split by "the
   skill loaded" against "it did not".
2. **Checks that read what is already recorded:** a call with a given input, one call before another, a cap on calls, on tool
   errors and on duration, and no repeated calls.
3. **Selection in a bundle, as one command.** A summary of which skill took each prompt, each skill's trigger rate across a whole bundle in one run, and bundle size as a variable (5, 20, 40 skills) with the context the descriptions cost.
4. **Facts and drift.** Save what silk learns at each stage as open files (tool surface, skill claims, run behaviour, evidence),
   keep an accepted baseline in the repository, and compare a new run with it in three steps: identical, then exact rules per kind
   of fact, then a judge for prose only. Only significant change is saved, for a person to accept. Wording that did not change in
   meaning is normalized to the baseline, so findings stay stable between runs. The judge that decides is itself tested against
   fixtures. A changed tool description is caught with no agent run.
5. **A safety kit:** a secret-leak scan, an "asked before acting" check, and a documented recipe for injected tool output.
6. **Freshness with more kinds of source.** A config file names where claims are checked: a documentation MCP server (today),
   a read-only JSON endpoint such as a docs search API, or an OpenAPI document that silk looks up without a model. Elastic's
   documentation stays the shipped example. The rule does not change: a verdict needs a quote found in what a declared source
   returned.
7. **Static lint, no agent run:** a skill's frontmatter, referenced files and size; a server's tool names, duplicates, definition
   size and missing annotations.
8. **Freshness of an MCP server:** the same check, with claims taken from the server's tool descriptions.
9. **Robustness:** prompt variants per scenario, a held-out set, and a train and validation split for tuning a skill's description.
10. **Comparing several versions at once:** every arm against a named baseline in one table, arms that vary the server, model or
   agent, one command for several agents, and a trend over stored runs.
11. **Trust in the eval:** judge calibration, a sample for human review, and a check that a suite fails against a deliberately
    broken skill.
12. **`silk draft` for MCP servers**, and parity across agents (cost and turns for Codex and Cursor, conversations beyond Claude,
    skills on Gemini and opencode).

## Not planned

- Claims that need a running product to check. A product that publishes its own specification can be a source; its behaviour is not.
- Pinning an older documentation version.
- Probing a server's authorization without an agent. silk drives agents.

## Facts and drift

The baseline idea in item 3, in more detail:

- A **fact** is a small JSON record with a kind, a subject, a stable key and a value. Kinds follow the stages: the tool surface, a
  skill's claims, a run's behaviour, and the evidence behind a verdict.
- Files are open and diff well: sorted keys, stable ids, no timestamps. They follow the layout of
  [nullean/snapshots](https://github.com/nullean/snapshots): a committed file, a file written by the run, a diff, and an explicit
  accept.
- A run is always compared with the **baseline**, never with the previous run, so many small changes cannot add up unseen.
- Names, schemas, exit codes and verdicts are compared exactly. Numbers use the trial statistics silk already has. Only prose is
  judged, and the judge must quote both sides, as it does today.
- Nothing is overwritten on its own. A significant change is written next to the baseline and fails the run until a person accepts it.

This is a design, not a feature. Nothing here runs today.
