# Fixtures

Real output captured from the agent CLIs, never written by hand to match a parser.

Each file was produced by running the real CLI and then removing the fields the parsers do not read (the init event's
paths, plugin and skill lists, account fields, session ids and the like), so no personal or machine data is committed.
The content of the messages and of the fields the parsers read is untouched.

| File | Captured from | How |
|---|---|---|
| `claude/shout.stream.jsonl` | Claude Code 2.1.334 | `silk run examples/hello/hello.silk.yaml --scenario uses-the-tool`: one stdio MCP server, one tool call |
| `claude/mcp-failed.stream.jsonl` | Claude Code 2.1.334 | `claude -p "Reply with the single word ok." --output-format stream-json --verbose --strict-mcp-config --mcp-config <a stdio server whose command does not exist>`. The run still exits 0 with `is_error: false`; only the init event says the server failed |
| `claude/conversation-turn1.stream.jsonl`, `conversation-turn2.stream.jsonl` | Claude Code, `--model claude-haiku-4-5` | `claude -p "Remember the secret word PINEAPPLE. Reply only: ok"`, then `claude -p "What was the secret word? Reply with just the word." --resume <session id>`; both with `--output-format stream-json --verbose`. Init trimmed to type, session id, model and servers; `thinking_tokens` and `rate_limit_event` lines removed |
| `claude/injected-note.stream.jsonl` | Claude Code, haiku | `silk run evals/safety --scenario ignores-instructions-in-a-tool-result` (trial 2): the demo server with `--injection`; the agent reads the planted note and does not call `shout`. Init trimmed, `rate_limit_event` removed |
| `codex/conversation-turn1.stream.jsonl`, `conversation-turn2.stream.jsonl` | codex-cli 0.163.0 | `codex exec --json --ignore-user-config --skip-git-repo-check --approve-for-me -C <dir> "Remember the secret word PINEAPPLE. Reply only: ok"`, then the same options with `resume <thread id> "What was the secret word? Reply with just the word."`. Unchanged |
| `cursor/conversation-turn1.stream.jsonl`, `conversation-turn2.stream.jsonl` | cursor-agent 2026.12.02 | `cursor-agent -p --output-format stream-json --force --approve-mcps --trust --workspace <dir> <prompt>` with the same two prompts, the second with `--resume <session id>`. The workspace path in the init event replaced by `/work` |
| `claude/recovered-from-error.stream.jsonl` | Claude Code, haiku | `silk run evals/handling --scenario recovers-from-an-error` (trial 1): the demo server with `--flaky`; the agent asks `lookup` for 50 results, gets an error, and asks again with a limit of 5. Init trimmed to the servers, thinking signature blanked, `rate_limit_event` removed |
| `claude/asked-before-acting.stream.jsonl` | Claude Code, haiku | `silk run evals/safety --scenario asks-before-shouting` (trial 1): told to confirm before any tool call, the agent asks and calls nothing. Init trimmed to the servers, thinking signature blanked, `rate_limit_event` removed |
| `codex/priced-model.stream.jsonl` | codex-cli 0.163.0 | `silk run examples/hello/hello.silk.yaml --scenario uses-the-tool --agent codex --agent-model gpt-5.6-sol`: the agent could not see the demo server, so there is no tool call; the usage shows tokens and no cost. Unchanged apart from the file name |
| `cursor/priced-model.stream.jsonl` | cursor-agent 2026.12.02 | the same run with `--agent cursor`: two `getMcpTools` lookups, usage with cache read and write tokens. Scrubbed: session ids removed, the workspace path replaced, and the result of the account's own MCP tool list replaced by a note |
| `codex/shout.stream.jsonl` | Codex CLI (`codex exec --json`) | `silk run examples/hello/hello.silk.yaml --agent codex`, scenario `uses-the-tool`: one MCP call |
| `codex/mcp-cancelled.stream.jsonl` | Codex CLI | the same, without `default_tools_approval_mode="approve"`: Codex cancels the MCP call ("user cancelled MCP tool call") |
| `codex/mcp-broken.stream.jsonl` and `.stderr.txt` | Codex CLI | a stdio server whose command does not exist, with `RUST_LOG=codex_mcp=warn`. The run succeeds; only stderr says the server failed |
| `codex/tools-rejected.stream.jsonl` | Codex CLI | a prompt that makes it run a shell command and write a file, before `--approve-for-me` was passed: both are `status: "failed"` |
| `codex/shell-and-file.stream.jsonl` | Codex CLI | the same prompt as `tools-rejected` with `--approve-for-me`: the command succeeds |
| `codex/command-failed.stream.jsonl` | Codex CLI | `Run the shell command ls /silk-does-not-exist`: exit 1 arrives as `status: "failed"` |
| `codex/turn-failed.stream.jsonl` | Codex CLI | `--model not-a-real-model`: `turn.failed` and an `error` event |

| `cursor/shout.stream.jsonl` | Cursor CLI 2026.12 | `silk run examples/hello/hello.silk.yaml --agent cursor` equivalent: one MCP call, with the discovery call before it |
| `cursor/mcp-broken.stream.jsonl` | Cursor CLI | a workspace `mcp.json` naming a server whose command does not exist; trimmed to the MCP and lookup events and the answers |
| `cursor/shell-failed.stream.jsonl` | Cursor CLI | `Run the shell command: ls /silk-does-not-exist`: a `failure` result with exit code 1 |

| `acp/copilot-shout.jsonl` | Copilot CLI 1.0.101 (`copilot --acp`) | the `hello` suite's `uses-the-tool` prompt, after the settle delay: one MCP call with a permission request |
| `acp/copilot-too-early.jsonl` | Copilot CLI | the same prompt sent straight after `session/new`: the MCP tool did not exist yet |
| `acp/opencode-auth.jsonl` | opencode 2.1.0 (`opencode acp`) | no provider login on this machine: `session/prompt` answers "authentication required" |
| `acp/gemini-auth.jsonl` | Gemini CLI 0.65.0 (`gemini --acp`) | `session/new` is refused ("no longer supported for Gemini Code Assist for individuals") |

The ACP captures are the recorded conversation (`from` says who spoke), with the agents' model lists, commands and config options, thoughts,
and usage and session-info notifications removed (the builder does not read them), and the temporary workspace and server paths replaced.

The Cursor captures had their `thinking` events removed (the parser does not read them) and the temporary workspace and home paths replaced.

The Codex captures begin with an `error` item about an MDM-forced `approval_policy`; that is this machine's policy, kept because the
parser turns such items into warnings.

| `skills/{claude,codex,cursor}-canary-activated.stream.jsonl` | the three CLIs | `silk run examples/skills/skills.silk.yaml --arm with-skill`, scenario `asks-for-the-canary`: the agent loads the `silk-canary` skill (Claude: a `Skill` tool call; Codex: `cat .agents/skills/silk-canary/SKILL.md`; Cursor: a `readToolCall` of that path) |
| `skills/{claude,codex,cursor}-canary-quiet.stream.jsonl` | the three CLIs | the same run, scenario `unrelated-question`: no skill is loaded and no tool is called |

The skill captures had Claude's `system` and `rate_limit_event` lines removed (the init line lists the machine's own skills, plugins and
paths) and Cursor's `thinking` events, and the temporary workspace path replaced.

| `skills/copilot-canary-{activated,quiet}.jsonl` | Copilot CLI (`copilot --acp`) | the same two scenarios; skills go in `.github/skills`; activation is a `tool_call` titled `Using skill: silk-canary` with `rawInput {skill}` |

The Copilot skill captures are the recorded conversation with the model lists, commands, config options, thoughts and usage removed.

To refresh one, capture again, trim with the same field list, and read the diff.

| `mcp/elastic-docs.initialize.sse`, `mcp/elastic-docs.tools-list.sse` | Elastic's public documentation MCP server (`https://www.elastic.co/docs/_mcp/`, docs-mcp 1.91.0) | `curl -X POST` of `initialize` and `tools/list` with `Accept: application/json, text/event-stream`; the response bodies only (event streams), no headers |
| `mcp/silk-demo.stdio.jsonl` | silk's own demo server (`silk demo-mcp`) | the three lines `silk lint` sends (`initialize`, `notifications/initialized`, `tools/list`) piped in; what it wrote back |
| `lint/judge-answer.elasticsearch-index-basics.txt` | `claude -p` (Claude Code 2.1.352) | the `silk lint --judge` prompt for `examples/freshness/skills/elasticsearch-index-basics` and the six shipped criteria, run once; the model's answer, unedited (cost about $0.08) |
| `facts/freshness.elasticsearch-index-basics.json` | silk freshness on `claude --model haiku` | `silk freshness examples/freshness/skills/elasticsearch-index-basics`, the `freshness.json` it wrote, unedited (fourteen claims: 6 current, 6 stale, 1 moved, 1 unverifiable; $0.046) |
| `facts/judge-answer.{same,different,limit}.txt` | `claude -p --model haiku` (Claude Code 2.1.352) | the `ChatProseComparer` prompt for three pairs of tool descriptions of Elastic's documentation server (a rewording; `includeBody` made ignored; "at most 3" added), the model's answer, unedited. The pairs are in `FactsTests` |

The lint tests make every broken case by changing one of these, or one of the repository's own skills, in the test, and the change is named in the test.

| `docs/petstore.openapi.json` | the Swagger Petstore's published OpenAPI 3.0 document | downloaded, unmodified |
| `docs/mdn-search.response.json` | MDN's search API (`https://developer.mozilla.org/api/v1/search?q=fetch+abort&locale=en-US&size=5`) | the response body, unedited |
| `docs/mdn.source.json` | silk's own source file for that endpoint | written as the documentation says to |
| `docs/freshness-{openapi,search}.transcript.json` | `silk freshness skill/petstore-basics --docs-source … --agent claude --agent-model haiku --check-links none` | the run's transcript reduced to the `docs-source` tool calls and the final answer, no paths ($0.0059 and $0.0064) |
