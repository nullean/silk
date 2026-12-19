# Conversations

A scenario normally has one prompt and one answer. A **conversation** scenario has several turns: a simulated user talks to the agent
in one session, the way a person would, and the checks and the judge grade the whole exchange.

```yaml
name: onboarding
simulator:
  model: claude-sonnet-4-6   # the model that plays the user (default: the judge's); max_tokens: 1000 by default
scenarios:
  - id: picks-a-deployment
    success_criteria: The agent helped the user choose between Serverless and Cloud Hosted.
    conversation:
      persona: A developer new to Elastic who prefers short answers.
      goal: Decide how to run Elasticsearch for a side project.
      opening: I want to try Elasticsearch. Where do I start?   # the first message
      script: [I do not want to manage servers]                 # or fixed messages, played in order before the simulator takes over
      max_turns: 6              # default 10
      max_tokens: 200000        # the agent's tokens over all turns
      max_duration_seconds: 300
    checks:
      - activated: elasticsearch-onboarding
      - answer_contains: {value: Serverless, turn: any}
      - answer_contains_any: {values: [trial, free], turn: 1, case_sensitive: false}
```

## How a conversation runs

1. The first message is the first `script` line, else `opening`, else the simulator writes it.
2. Each message is one agent run that **resumes the same session**; after the first turn nothing is replayed to the agent.
3. When the script is used up, the simulator reads the conversation so far and writes the next message, or ends it with `<done/>`
   (the goal is met) or `<stuck/>` (more messages would not help).
4. The conversation also ends at `max_turns`, `max_tokens` or `max_duration_seconds`, or when a turn fails.

The reason is stored as `termination` (`done`, `stuck`, `max_turns`, `max_tokens`, `max_duration`, `agent_error`, `simulator_error`)
and shown in the report. It is information, not a verdict: only a failed agent run or an unreachable simulator fails the trial.

## Checks and the judge

- `answer_contains`, `answer_contains_any`, `answer_matches` and `answer_length` **must say which turn** with the long form's
  `turn:`: a number (1 is the first), `final` (the last turn) or `any` (at least one turn; not for `answer_length`). Outside a
  conversation `turn:` is an error.
- `called`, `not_called` and `activated` look at the tool calls of every turn together.
- The judge sees every turn: what the user said, which tools ran with their results, and the agent's answer, plus how the conversation
  ended. It never sees the agent's reasoning, and evidence quotes are still verified against what it was shown.
- `silk grade` replays a stored conversation without running anything, simulator included.

## Limits

- **Claude, Codex and Cursor** continue a session: Claude and Cursor with `--resume <session id>`, Codex with `codex exec resume <thread id>`. Each reports the id on
  the first turn and silk passes it to the next. The ACP agents (Copilot, Gemini, opencode) fail a conversation scenario instead of replaying it: ACP continues a
  session with `session/load`, which Copilot advertises, but silk has not verified it against a real agent.
- A Codex conversation leaves its threads in Codex's own home (`~/.codex/sessions`): the one-shot runs use `--ephemeral`, a conversation cannot, since the thread
  must outlive the turn.
- Not in the **Docker sandbox**: the session would not outlive the first container.
- `simulator:` takes `model` and `max_tokens` only. `temperature` is rejected: the Claude API refuses it on current models, and
  the judge backends already follow the same rule.
- The simulator's own tokens are not counted against `max_tokens` or in the usage; they are the judge-side cost.
- `{{env.KEY}}` is substituted in `prompt` only, not in conversation messages.
