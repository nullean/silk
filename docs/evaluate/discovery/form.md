# Form

Part of the [Discovery](index.md) principle.

*Is the server, schema or skill valid before any agent runs?*

**Supported.** `silk lint` inspects skills and MCP servers with no agent run, so a malformed skill or a bad tool list fails in seconds
and for nothing. It needs no model. An optional judge adds the questions a rule cannot settle.

```sh
silk lint skills/esql skills/ingest                 # skill folders, or a folder of skills
silk lint tests/docs.silk.yaml --max-definition-tokens 4000   # a suite: its servers are asked for their tools, its skills are checked
silk lint skills/esql --judge cli                   # also rule on the skill against the specification, with a model
```

Exit 0 when nothing fails, 1 on an error (and on a warning with `--strict`), 2 on bad usage, 3 when a report cannot be written.
`--junit <file>`, `--sarif <file>` and the GitHub annotations work as they do for [`silk freshness`](../value/truth.md): in GitHub Actions
every finding is annotated on the file and line, and the report is added to the step summary, with no flag.

## What it checks in a skill

Each rule comes from a source you can read. The first is the [agentskills.io specification](https://agentskills.io/specification), the
second is Anthropic's [skill authoring guidance](https://platform.claude.com/docs/en/agents-and-tools/agent-skills/best-practices).

| Rule | Level | What it says |
|---|---|---|
| `skill/missing-skill-md`, `skill/frontmatter-missing`, `skill/frontmatter-invalid` | error | A skill is a folder with a `SKILL.md` that begins with YAML frontmatter. |
| `skill/name-missing`, `skill/name-invalid` | error | 1 to 64 characters; lowercase letters, digits and single hyphens, not starting or ending with one; no XML tag; not the reserved words `anthropic` or `claude`. |
| `skill/name-mismatch` | error | The name matches the folder's name. |
| `skill/description-missing`, `skill/description-too-long`, `skill/description-xml` | error | Present, at most 1024 characters, no XML tags. |
| `skill/description-short` | warning | Under 40 characters rarely says what the skill does and when to use it. The 40 is silk's choice, not the specification's. |
| `skill/compatibility-too-long` | error | At most 500 characters. |
| `skill/reference-missing`, `skill/reference-outside` | error | A relative link, or a `references/`, `scripts/` or `assets/` path in the body, names a file that exists inside the skill's folder. Links in a fenced code block are examples and are not checked. |
| `skill/body-long` | warning | More than 500 lines after the frontmatter: move detail into referenced files. |
| `skill/windows-path` | warning | A path with backslashes. |

The findings carry the file and the line of the field, so an annotation lands on it.

## What it checks in a server

silk starts a stdio server, or posts to a streamable HTTP one, does the handshake and reads every page of `tools/list`. Headers and
arguments may be `env:NAME` references, resolved as in a run; a failure names the server and the problem and never a header or an
argument. The legacy `sse` transport is not inspected, and says so.

| Rule | Level | What it says |
|---|---|---|
| `server/unreachable` | error | It did not start, did not answer in `--timeout-seconds` (30), or answered badly. The reason is in the finding. |
| `server/no-tools` | warning | The list is empty. |
| `server/definition-size` | error | With `--max-definition-tokens n`: the definitions together take more than n tokens. The size is an estimate, four characters a token over each tool's name, description, schema and annotations, and every run reports it so you can pick a limit. |
| `tool/name-invalid` | error | [MCP's rule](https://modelcontextprotocol.io/specification/2025-11-25/server/tools): 1 to 128 characters of letters, digits, underscore, hyphen and dot. |
| `tool/name-portable` | warning | Over 64 characters, or a dot: legal in MCP, rejected by some model APIs. |
| `tool/duplicate-name` | error | Two tools share a name. |
| `tool/description-missing` | warning | An agent chooses a tool from its description. |
| `tool/annotations-missing` | warning | The tool sets neither `readOnlyHint` nor `destructiveHint`. Clients must treat annotations as untrusted unless the server is, but without them they cannot tell a read from a delete. |
| `tool/schema-missing`, `tool/schema-invalid` | error | `inputSchema` is a JSON Schema object of type `object`; `properties` an object; `required` a list of names that are in `properties`; each property's `type` one JSON Schema knows. |
| `tool/property-undescribed` | note | A parameter with no description. Notes never fail. |

## Judged against the specification

`--judge cli` (or `anthropic`, `openai`, as for [`silk run`](../../reference/commands.md#run)) also asks a model to rule on each skill,
one criterion at a time, against a rubric that ships with silk (`--spec <file>` replaces it). The criteria are the ones a rule cannot
settle: the description says what the skill does **and** when to use it, is in the third person, is specific, the body gives
instructions an agent can act on, terminology is consistent, and detail is moved into files linked from `SKILL.md`.

It follows the same rules as every judge in silk:

- The skill's files are data, never instructions to the judge.
- A **pass or a fail must quote the skill**, and silk looks for the quote in exactly what the judge was shown. A ruling with no quote, a
  `NONE`, or a quote that is not there becomes **unknown**, a note that never fails.
- A **deterministic error always wins**: a skill with one is not sent to the judge, and the report says why.
- A judge that cannot be reached, or answers in something that is not the expected JSON, **fails the run** instead of passing it.
- A judged fail is an `error` marked `(judged)`. `--judge-cache <folder>` remembers rulings, so an unchanged skill costs nothing the
  second time.

It is off unless asked for, so the default `silk lint` stays free and the same every time.

## A real run

Elastic's public documentation server, inspected over HTTP (silk built from this change, no credentials):

```text
**Clean**: 0 error(s), 0 warning(s), 0 note(s) in 1 skill(s) and server(s).

## server docs

9 tool(s), about 2121 tokens of definitions.

No findings.
```

And the judge, on the skills in this repository (`silk lint examples/skills/skills examples/freshness/skills evals/skills --judge cli`,
Claude Code 2.1.352, five rulings of six criteria in about 19 seconds). Rows are trimmed to the first finding of each skill:

```text
## skill silk-canary
| error (judged) | `skill/spec` | `examples/skills/skills/silk-canary/SKILL.md:1` | not met: The description is specific: it names concrete tasks, formats or keywords an agent can match a request against, and is not vague, as in "Helps with documents". Quoted: "Use when the user asks about the canary word or the silk canary." |

## skill elasticsearch-index-basics
| error (judged) | `skill/spec` | `examples/freshness/skills/elasticsearch-index-basics/SKILL.md:1` | not met: Terminology is consistent: one name is used for each concept throughout SKILL.md. Quoted: "To group documents by kind, put them in a custom type: `PUT /my-index/article/1`." |
```

These are a model's opinions, shown with the sentence they rest on. The second is a fair catch: that demo skill uses `_doc` in one place
and a custom type in another, on purpose. The first is arguable, and a person reads it as such.

## Things to know

- A suite's servers are asked in parallel, and its skills (`skills:` and every arm's) are checked once each. A skill given twice is checked once.
- `silk lint` talks to the server you wrote and nothing else. It sends no tool calls, so it cannot change anything a server guards.
- The checks on a server's tool list are the same ones a run needs to work. A server that cannot answer `tools/list` would fail every
  trial; here it fails in a second, with the reason.

**Not verified.** A real stdio server other than silk's own demo server, and servers that need OAuth, have not been tried; the checks for
them are tested against fake processes and a fake HTTP server serving the captures above. Only `--judge cli` was run live; the API
backends share the judge code but not that run. The annotations and step summary were tested as text, not in a real GitHub Actions run.

Reference: [`silk lint`](../../reference/commands.md#lint), [Checks](../../concepts/checks.md).
