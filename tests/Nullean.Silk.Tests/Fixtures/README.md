# Fixtures

Real output captured from the agent CLIs, never written by hand to match a parser.

Each file was produced by running the real CLI and then removing the fields the parsers do not read (the init event's
paths, plugin and skill lists, account fields, session ids and the like), so no personal or machine data is committed.
The content of the messages and of the fields the parsers read is untouched.

| File | Captured from | How |
|---|---|---|
| `claude/shout.stream.jsonl` | Claude Code 2.1.334 | `silk run examples/hello/hello.silk.yaml --scenario uses-the-tool`: one stdio MCP server, one tool call |
| `claude/mcp-failed.stream.jsonl` | Claude Code 2.1.334 | `claude -p "Reply with the single word ok." --output-format stream-json --verbose --strict-mcp-config --mcp-config <a stdio server whose command does not exist>`. The run still exits 0 with `is_error: false`; only the init event says the server failed |

To refresh one, capture again, trim with the same field list, and read the diff.
