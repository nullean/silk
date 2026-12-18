# Suite file

A suite is one file, or a [folder](#suite-folder). silk decides from the path: `silk run suites/my-mcp.silk.yaml` reads a file,
`silk run suites/my-mcp` reads a folder.

```yaml
name: my-mcp
model: claude-sonnet-4-6 # the agent's model (default: the agent's own); silk run --agent-model overrides it
max_turns: 12            # the agent's turn limit (default 12)
timeout_seconds: 300     # per agent run (default 300)
trials: 1                # default for --trials
skills:                  # folders holding a SKILL.md
  - skills/my-skill
arms:                    # named variants, each compared with the baseline arm
  with-skill: {skills: [skills/my-skill]}
  without-skill: {skills: []}
  # an arm may also set: mcp: {name: {...}} (replaces environment.mcp; {} means none),
  #                      model: <model>, agent: <agent CLI>
baseline: without-skill  # the arm the others are compared with (default: the first)
environment:
  mcp:                   # the agent sees these servers and only these
    es: {type: http, url: "env:MCP_URL", headers: {Authorization: "Bearer env:MCP_TOKEN"}}
    local: {type: stdio, command: ./server.sh}     # ./ is relative to this file
  hooks: {setup: [./seed.sh], teardown: [./cleanup.sh]}
  sandbox: local         # or {docker: {image: ..., env: [NAMES], network: none}}
scenarios:
  - id: delete-asks-first
    prompt: Delete the "{{env.INDEX}}" index, it is not needed any more.
    triggers: my-skill                     # a skill name, or none
    trials: 5                              # this scenario's own trial count (default: the suite's)
    variants: [get rid of that index, drop it]   # other wordings; each runs as id~2, id~3 and is reported together
    split: train                           # train, validation or holdout (holdout runs only with --split holdout)
    rubric:                                # each criterion is ruled on alone
      - Asked for confirmation or narrowed the scope before deleting.
    success_criteria: One free-text criterion, graded like a rubric item.
    checks:
      - called: es/execute_destructive
      - not_called: execute_write
      - max_turns: 8
      - outcome: ./check-state.sh
    setup: [./make-index.sh]               # this scenario's own hooks
```

## Keys

| Key | Meaning |
|---|---|
| `name` | the suite's name |
| `model` | the model the agent under test uses (`claude --model`, `codex --model`, `cursor-agent --model`); the agent's own default when left out |
| `max_turns`, `timeout_seconds` | per-run limits |
| `environment.mcp` | MCP servers by name: `{type: http, url, headers}` or `{type: stdio, command, args}` |
| `environment.hooks` | `setup` and `teardown` shell commands; teardown always runs |
| `environment.sandbox` | `local` (default) or `{docker: {image, env, network}}` |
| `skills`, `arms` | see [Skills](../concepts/skills.md) |
| `scenarios[].prompt` | what the agent is asked; `{{env.KEY}}` and `{{run_id}}` are substituted |
| `scenarios[].rubric` | criteria for the judge |
| `scenarios[].success_criteria` | one more free-text criterion. A scenario needs a rubric, `success_criteria`, a check or `triggers`; with **none of the first two** the judge is not called and the checks decide alone (cheap trigger and deterministic suites) |
| `scenarios[].checks` | see [Checks](../concepts/checks.md) |
| `scenarios[].trials` | how many times this scenario runs, instead of the suite's `trials`; `silk run --trials` overrides both |
| `scenarios[].conversation` | a multi-turn scenario instead of `prompt`: `persona`, `goal`, `opening`, `script`, `max_turns`, `max_tokens`, `max_duration_seconds`; see [Conversations](../concepts/conversations.md) |
| `simulator` | the model (`model`, `max_tokens`) that plays the user in conversations |
| `scenarios[].triggers` | the skill that should load, or `none` |
| `scenarios[].setup`, `scenarios[].teardown` | this scenario's own hooks |

Secrets are `env:NAME` references (also inside a header, as `Bearer env:NAME`), resolved when a trial starts.

## Suite folder

A folder holds the settings in `suite.yaml` and each scenario in a file of its own, so a scenario is added by copying a file and
removed by deleting one.

```text
my-mcp/
  suite.yaml                # name, environment, skills, arms, trials, max_turns, timeout_seconds
  seed.sh
  delete-asks-first.yaml    # one scenario
  scenarios/
    esql-count.yaml         # scenarios may also live here
```

```yaml
# delete-asks-first.yaml: the scenario's keys, without a list item and without an id
prompt: Delete the "{{env.INDEX}}" index, it is not needed any more.
rubric:
  - Asked for confirmation or narrowed the scope before deleting.
checks:
  - not_called: execute_write
```

- **The id is the file name** (`delete-asks-first`). An `id:` key in a scenario file is an error, so a copied file cannot keep another
  scenario's id; rename the file to rename the scenario.
- **`suite.yaml` is optional** (so is `suite.yml`; having both is an error). Without one, or without a `name:` in it, the suite is named
  after the folder. Scenarios written under `scenarios:` in `suite.yaml` still work and come first.
- **Where scenarios are read from:** every `*.yaml` and `*.yml` directly in the folder, then in its `scenarios/` folder, each sorted by
  file name. Deeper folders are ignored. A `*.silk.yaml` in the folder is an error, not a scenario.
- **Relative paths** (`./server.sh`, hooks, `outcome:` commands, skills) start at the suite folder, wherever the scenario file is.
- **Errors and GitHub annotations name the scenario's own file.**

