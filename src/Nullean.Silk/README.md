# Nullean.Silk

Evaluate MCP servers and agent skills by driving real agent CLIs (Claude Code, Codex, Cursor and Copilot end to end; Gemini and opencode are wired but not run end to end)
against scenarios, then grading what they did with deterministic checks and an LLM judge working from a written rubric.

This package is the core: the scenario model, the normalized transcript, checks, judging and scoring. It starts no
agent process itself. See [nullean/silk](https://github.com/nullean/silk) for the `silk` command line.

Pre-release: the API is not stable yet.
