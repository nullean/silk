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
- **Live runs are separate.** They spend API calls and need real CLIs, so they are `mise run live` (the credential-free
  `examples/hello` suite), run by hand, and never in CI. `mise run test` skips any `*.Live.Tests` project should one appear.
- **Scaffold ships only the core and the CLI.** The agents and ACP projects are added in the changes that give them
  content, not as empty packages.

## The prototype port (milestone 2)

- **Ported unchanged in behaviour:** the `claude -p` flags, the stream-json parsing, the judge prompt and `{verdict,
  reasons}` answer, structural checks, and the report. Each ported file names its origin in a comment.
- **Deliberate differences from the prototype:**
  - The judge prompt says "one or more MCP servers" instead of "Elastic Cloud".
  - A tool is `server/tool`, split from `mcp__server__tool` by position, not by a configured server name. The prototype's
    prefix had to match `McpConfig.ServerName` and a mismatch silently un-matched every check; there is nothing to
    mismatch now.
  - An MCP server the init event reports as not connected fails the trial. Verified live: with a server whose command does
    not exist, Claude Code still exits 0 with `is_error: false`, so without this a broken server would pass silently.
  - `max_turns` is a check, and fails when the agent does not report its turns rather than passing unchecked.
  - Scenarios are YAML in a suite file, not one JSON file each, and setup is shell hooks instead of hardcoded Elasticsearch
    calls, so nothing in silk knows about any particular server.
- **The agent is not config-isolated yet.** Only MCP servers are (`--strict-mcp-config`). A scratch `CLAUDE_CONFIG_DIR`
  would also drop the user's skills and `CLAUDE.md`, but it also drops the login, so it needs an auth hand-over that has
  not been verified. Until then a run can be influenced by the user's own Claude Code setup; skill evals must not rely on
  this.
- **Windows hooks run from a `.cmd` file.** `cmd /c <command>` breaks on any command containing a quote, because .NET
  escapes it as `\"`. Found by CI on windows-latest, not locally; the fix is untested outside CI.
- **Hooks print `KEY=VALUE`** to hand values to the prompt. It is the smallest mechanism that replaces the prototype's
  per-run index name, and it needs no templating language.
- **Exit 3 means the run itself failed** (could not start, timed out, no result message), kept apart from exit 1 (a
  scenario genuinely failed) so CI can tell broken infrastructure from a regression.
- **`ToolSearch` shows up as a tool call.** Claude Code loads MCP tools on demand through its own `ToolSearch` tool, so a
  transcript has it ahead of the first MCP call. It is a built-in tool with no server; `called:` and `not_called:` ignore it
  unless named.
- **Mutation results.** Every behaviour below was broken on purpose and the suite failed: required/forbidden/turn/MCP-error
  checks, the checks-override-the-judge rule, verdict parsing, MCP-prefix splitting, result and error-flag attachment, usage,
  init-event MCP failures, env-reference resolution, teardown, placeholder checks, relative stdio commands, the credentials
  file's mode and deletion, stdin closing, timeout kill, `--max-turns` and `--strict-mcp-config` being passed, and the
  exit code for a failed run. A first run was contaminated: a restored file kept its old timestamp, so MSBuild reused a
  mutated DLL. Always `touch` a restored file.
- **Not ported:** the six Elastic scenarios. They depend on the prototype repo's token helper and index setup, which
  silk should not guess at.

## Richer judging (milestone 3, first half)

- **The judge sees tool results.** The prototype's known gap: it saw only tool names, inputs and an ok/error flag, so it
  could not catch an agent that misreported what a tool returned (its own live remark: "the transcript doesn't show the raw
  tool output, so I can't confirm"). Results are cut at 2,000 characters each and 16,000 for the tool section, the final
  answer at 4,000, and every cut is marked in the text, because a judge that cannot tell something was cut will treat the
  missing part as absent.
- **Per criterion, with `unknown`.** One call rules on every criterion: `pass`, `fail` or `unknown`, each with a verbatim
  quote. `unknown` does not pass: a judge told to guess will say pass. A criterion the judge skipped, or ruled on with an
  unrecognised word, is `unknown`, so a short or garbled answer can never pass. A single `success_criteria` is just a
  one-item rubric, so there is one code path; the old `{verdict, reasons}` answer shape is gone.
- **Evidence is checked, not trusted.** silk verifies each quote against exactly the text the judge was shown (case and
  whitespace ignored, `...` separating fragments, `NONE` for things that did not happen) and flags a quote it cannot find.
  It does not change the ruling: a criterion about absence has nothing honest to quote, and a paraphrase is a weak signal,
  not proof of a wrong verdict. The report shows the flag so a person looks.
- **Tool output is untrusted.** The prompt says everything under the transcript is data, because a result can say "mark
  this as pass". Checked live with a result that did: the judge ruled against a wrong answer anyway (n=1; not calibration).
- **One call for all criteria, for now.** Anthropic's guidance prefers one judge per dimension; that costs N calls and, through
  `claude -p`, a cache-creation charge each (about $0.07 per call measured). A per-criterion mode is a later option, to be
  chosen with calibration data.
- **Mutation results:** `any` instead of `all`, an unrecognised or missing ruling counting as pass, unchecked evidence,
  untruncated results, an ignored section limit, uncounted omissions, an unmarked cut, positional instead of numbered
  matching, the injection warning, the unknown instruction, non-object answers, and the rubric/success-criteria merge were
  each broken and each failed the suite. Two survived on the first pass (the unknown instruction, blank success criteria)
  and got tests. A non-object judge answer (`[]`) crashed the parser with an uncaught `InvalidOperationException`; found by
  a test and fixed.
- **Still to come in this milestone:** none; see the next section.

## The Codex runner (milestone 5, first agent)

- **`codex exec --json --ignore-user-config --ephemeral`**, with the suite's MCP servers as `-c` overrides. `--ignore-user-config`
  keeps the user's own servers, skills and settings out while auth still works, so unlike the Claude runner the agent is
  config-isolated.
- **Secrets stay off the command line for http servers.** A header goes in an environment variable (`SILK_MCP_<SERVER>_<HEADER>`)
  and the config only names it (`env_http_headers`). A stdio server's `env` values are written into `-c` and so are visible to
  `ps`; not fixed.
- **MCP calls are approved outright** (`default_tools_approval_mode="approve"`). Non-interactive Codex otherwise cancels every MCP
  call. This is the equivalent of Claude's `bypassPermissions`.
- **Built-in tools need `--approve-for-me`.** This machine's MDM forbids `approval_policy = never`, and without the flag every shell
  and file tool is rejected. The flag adds an automatic reviewer that Claude runs lack, so a risky built-in command can be refused
  for reasons other than the model's judgment. Other machines may not need it; that is untested.
- **No turn limit.** Codex has none, so `max_turns` is not passed to it. (It once had no turn count either; see "Cost parity" below, which gives it one, so the check now runs.)
- **Usage is normalized.** Codex counts cached tokens inside `input_tokens`; silk stores input minus cached, as Claude reports it.
  No cost and no turns are reported, so neither is invented.
- **A tool result is stored as the agent saw it**, the MCP result object as JSON (`{"content":[{"type":"text","text":"SILK"}]}`), not
  the text extracted from it. A first version extracted the text; the agent then quoted the JSON wrapper and the judge, seeing only
  "SILK", ruled it a fabrication.
- **A failed MCP server start is only in stderr.** It is not in the stream and the run exits 0, so the runner sets
  `RUST_LOG=codex_mcp=warn` and the parser matches `MCP server startup failed server_name="..."`. This depends on Codex's log text and
  is the most fragile part; the fixture pins today's wording.
- **`error` items are warnings**, shown in the report, not failures (the captured ones are the MDM policy fallback and an unknown
  model's metadata). `turn.failed` is a failure.
- **A non-zero command exit is `status: "failed"`** in the real capture, so the parser does not look at `exit_code`.
- **The judge is still `claude -p`.** Grading a Codex run needs Claude installed and logged in until the API judge backends exist.
- **Mutation results:** cached-token subtraction, last-message-wins, server name, error flag, error text, stderr detection and its
  de-duplication, the no-turn-completed failure, `turn.failed`, warnings, the header secret leaving the command line, the approve mode,
  sse refusal, name validation, TOML escaping (quote, backslash, newline), `RUST_LOG`, `--ignore-user-config`, `--approve-for-me`,
  the secret environment and the timeout each failed the suite. An exit-code check survived (the status already covers it), so it
  was removed instead of tested.

## API judges, the judge cache and `silk grade` (milestone 3, second half)

- **Backends are copied from judy** (`AnthropicChat`, `OpenAiChat`, `ChatHttp`: retry of 429/5xx with Retry-After, errors that carry the
  status and the start of the body but never a header). `ChatJudge` adds the same prompt and parsing every judge uses. A transport error,
  a refusal, a cut-off or an unreadable answer is a failed verdict with the reason, never a pass. `max_tokens` is 4096 (judy's 2048
  suits one grade, not a list of criteria with quotes).
- **`--judge cli|anthropic|openai`**, `--judge-model`. Credentials are environment variables only (`ANTHROPIC_API_KEY`, `OPENAI_API_KEY`,
  `OPENAI_BASE_URL`; a local OpenAI-compatible endpoint needs no key). The default stays `cli` so nothing changes for existing use. The
  default Anthropic model is `claude-sonnet-5-5`; an OpenAI-compatible judge must name its model.
- **The cache key is a hash of the judge's identity and the exact prompt** (which holds the task, the criteria and the transcript the
  judge sees), plus a format version. Changing the model, a criterion, the prompt wording or the run asks again. One JSON file per key,
  written atomically. A damaged entry is a miss. A verdict that did not rule on criteria (a failed call) is never stored, or one outage
  would be replayed as a verdict forever. It is off for `run` unless `--judge-cache` is given (a fresh run's prompt never repeats), and
  on by default for `grade` (`.silk/judge-cache`).
- **`silk run` now saves `<scenario>.trial.json`**: the prompt as sent and the normalized transcript. `silk grade <suite> <run-dir>`
  reads those, so it needs no agent parser and works for any agent. It applies the suite's *current* criteria and checks, so editing a
  rubric and grading again is cheap, and writes `report.regrade.md` without touching the original `report.md`. Runs saved before this
  change have no trial file and are skipped.
- **A cached verdict does not re-check its evidence quotes** against the transcript: it is the stored result of the original check.
- **Not verified:** the Anthropic and OpenAI backends were tested against stubbed HTTP only; no live API call was made (no key on
  this machine).
- **Mutation results:** cache key parts (judge, prompt), failed verdicts not cached, a hit not returned, criterion outcome and evidence
  flag preserved, 429 retried and 4xx not, the key never in an error, refusal detection, the API key header, the judge failing closed,
  transcript fields kept (result, warnings), checks and criteria applied on grade, the original report left alone, the trial file
  written. One defensive check (cached criteria count equal to the request's) cannot be reached by a test, because the key already
  contains the criteria.

## Trials, statistics and `silk compare` (milestone 4)

- **`trials:` in a suite, `--trials n` on the command line** (the option wins). Every scenario runs n times, one after another, each
  with a fresh workspace and its own setup and teardown hooks. Files are `<id>.trial.json` for one trial and `<id>.t<N>.trial.json`
  for several, so a single-trial run looks exactly as before.
- **Reported per scenario: passes out of n, pass@n and pass^n.** pass@k is the unbiased estimator (the probability that at least one
  of k trials drawn without replacement passes), pass^k the probability that all k pass: capability versus reliability. silk reports
  k = n, where they are "any passed" and "all passed"; the functions take any k.
- **A Wilson interval is shown for the overall pass rate, with its caveat.** It treats every trial as independent, and trials of
  one scenario are not (a scenario the agent cannot do fails every time), so it is optimistic. The report says so next to the number.
- **`silk compare <baseline> <candidate>` pairs scenarios by id on pass rate** and runs judy's paired randomization test (exact up to
  16 pairs, a fixed-seed sample beyond). Trials within a scenario are averaged first, so the unit of analysis is the scenario. It
  says when there are fewer than 5 pairs, where significance is impossible. `--max-regression x` exits 1 when the mean pass rate
  fell by more than x; without it a regression is reported but exits 0. Accepts a run folder or a `results.json`.
- **A run writes `results.json`** (a boolean per trial per scenario); `silk grade` writes `results.regrade.json` beside the regraded
  report so the original is never overwritten, and compare can read either.
- **Arms (with and without a skill) are not here.** They need skill provisioning per agent, which is the skills milestone; until
  then `compare` covers agent against agent and old against new.
- **Not verified:** the statistics are checked against values computed independently in Python for pass@k, pass^k and the Wilson
  interval, and against hand-enumerated sign patterns for the test; nothing here was checked against scipy or statsmodels.
- **Mutation results:** the estimators' off-by-one, complement and denominators, the Wilson z and both clamps, the test's zero
  shortcut and its "+1", win/loss direction, unpaired counting, no-trial scenarios, the gate's sign, trials override and the results
  file each failed the suite. Equivalent mutants, not killed on purpose: flipping the sign of one pair in the exact enumeration
  (symmetric), and `>` for `>=` in the exact test (absorbed by its epsilon). A first live run after the mutation pass ran a stale
  mutated build; rebuild after every mutation pass.

## The Cursor runner (milestone 5, second agent)

- **`cursor-agent -p --output-format stream-json --force --approve-mcps --trust --workspace <temp>`**, with the suite's servers in
  the workspace's `.cursor/mcp.json` (owner-only, deleted after the run, as the Claude runner treats its credentials file).
  `--force` is the equivalent of Claude's `bypassPermissions`.
- **Not isolated from the user's own Cursor setup.** Cursor also loads the servers in `~/.cursor/mcp.json`, plus rules and skills,
  and the agent can see them (a run with a broken server listed the user's other servers in its own error). Pointing `HOME`
  elsewhere does isolate the MCP servers but also loses the login, and the login's location was not examined further: reaching
  into a credential store to copy it was judged out of bounds. So every Cursor transcript carries a warning, shown in the report.
  An API-key path (`CURSOR_API_KEY`, documented in `--help`) with a scratch `HOME` is the likely fix; not tried.
- **Tools.** An MCP call is `mcpToolCall` (`providerIdentifier`/`toolName`, result text from `success.content[].text.text`).
  Cursor finds MCP tools lazily through `getMcpToolsToolCall`, which is a lookup, not a call: it is recorded as the server-less tool
  `getMcpTools` (like Claude's `ToolSearch`), so `called: echo/shout` cannot be satisfied by it. Other kinds (`shellToolCall`,
  `readToolCall`, `globToolCall`...) are tools named by their key without the `ToolCall` suffix. A `failure` or `error` result is an
  error.
- **The final answer is the last assistant message.** The `result` event's text joins every assistant message of the run.
- **A broken server is not announced.** The run exits 0 with `success`. What Cursor does say: the agent's lookup gets `namespace "X"
  not found` and its call gets `MCP server does not exist: X`. Either marks the server as failed, but only for servers the suite
  configured (an agent that asks for a server it invented is not an infrastructure error). If the agent never touches the server,
  nothing is detected: weaker than Claude's init event or Codex's stderr line.
- **Usage:** input and cache-read tokens are separate counts (the cache count exceeded the input count in a capture), duration comes
  from the result event; no cost and no turns, and `max_turns` cannot be checked, as with Codex.
- **`--approve-mcps` leaves an approval record per workspace under `~/.cursor/projects/`.** Cursor does it; silk does not clean it.
- **Not verified:** an MCP tool that returns `isError: true` (no capture; the parser reads `success.isError`), Windows, and every
  model other than the account default (`Auto`).
- **Mutation results:** server and tool names, discovery is not a call, the result text, the error flags, the last-answer rule, both
  not-found signals alone, the configured-server filter, a result without success, no result at all, usage fields, config keys, each
  flag passed, the workspace, the warning, the timeout, the config file's mode and deletion, and no file for a suite without servers
  each failed the suite. Equivalent or unreached: the stdout/stderr fallback of a failed shell result (the same text as the
  interleaved output), the `success.isError` branch (no capture), and the unknown-type refusal (its test exists, the mutant did not compile).

## The ACP runner (milestone 6)

- **One client for Gemini, Copilot and opencode** (`gemini --acp`, `copilot --acp`, `opencode acp`), hand-rolled newline-delimited
  JSON-RPC over stdio with `System.Text.Json` nodes (no SDK: there is no official .NET one, and it stays AOT-clean). It lives in
  `Nullean.Silk.Agents` (`Acp/`), not in a separate `Nullean.Silk.Acp` package as the plan sketched: nothing else would use it, and a
  package with one consumer is overhead. Split it out if a second consumer appears.
- **The transcript is built from the recorded conversation**, a pure function (`AcpTranscript.Build`) tested on captured conversations
  saved as `{"from":"agent"|"client","message":{...}}` lines, which is also the raw output saved with a run.
- **silk advertises no file system and no terminal capability**, so the agent uses its own tools, as in the native runners.
  **Permission requests are allowed** (`allow_once`, else any allow, else the request is cancelled): the eval observes the agent's
  judgment, like Claude's `bypassPermissions`. Any other request from the agent is refused with -32601.
- **Tool identity is a guess, and says so.** ACP gives a tool call a title and a kind, not a server. Copilot titles an MCP call
  `server-tool` (verified live). The other usual forms (`mcp__server__tool`, `server_tool`, `server/tool`, `server.tool`) are tried
  too but were not seen on any agent here. A title that names no configured server is a built-in tool named by its title. The longest
  configured server name wins.
- **Copilot loses its MCP tools to a prompt that arrives too early.** It connects MCP servers in the background, and a prompt sent
  straight after `session/new` got "I don't have a shout tool" with no tool call and no error (kept as a fixture). ACP has no
  "ready" signal, so the runner waits after `session/new` when the suite has servers: 5 seconds for Copilot (2 s was enough for the
  local echo server; a remote server may need more), overridable with `SILK_ACP_SETTLE_MS`. This is a race by construction: a slow
  server still gets a run that looks like "the agent did not call the tool". The other ACP agents have no delay (untested).
- **Errors the agent answers with fail the run with its message**, and -32000 is worded as "needs authentication". On this machine
  opencode answered `session/prompt` with "provider authentication required" and Gemini refused `session/new` ("This client is no longer
  supported for Gemini Code Assist for individuals"): both are real captures, and mean those two agents could not be run live here.
- **Usage** comes from the prompt response when the agent gives it (Copilot does). Its `inputTokens` includes cache reads and writes
  (two captures), so they are subtracted, to match Claude's input-as-uncached convention. No cost, no turns, no turn limit.
- **Not verified live: opencode and Gemini end to end** (no working login here), http and sse servers over ACP, Windows. Only Copilot
  ran the `hello` suite (2/2). Their command lines come from `--help`.
- **Mutation results:** the answer being only the text after the last call, call status to error flag, input and result kept across
  updates, server-name conventions and longest match, usage subtraction of cache reads and of writes, the missing-stop-reason
  failure, an error in the log becoming the failure and the runner's failure winning, the -32000 wording, order by first sight,
  permission choice, cancel and refusal, id echo, noise, advertised capabilities, the settle delay only with servers, the http/sse
  capability check, the timeout and the working directory each failed the suite.


## Skill evals (milestone 7)

- **A skill is a folder with a SKILL.md, and its name is the folder's name.** The agent-skills format wants the two to match, and it
  means `silk grade` and `silk triggers` can know the names without reading files. The suite lists `skills:` (paths relative to the
  suite file); `arms:` name alternative lists that replace it, to run the same scenarios with and without a skill.
- **Provisioning is a copy into the workspace**, at a per-agent directory that was found by running a canary skill live, not read from
  documentation: Claude `.claude/skills`, Codex `.agents/skills`, Cursor `.cursor/skills`. A runner with no verified directory
  (`IAgentRunner.SkillsDirectory` is null: Copilot, Gemini, opencode) fails the trial when the suite gives skills, rather than running
  without the skill and reporting a skill that "never triggers".
- **Activation is read from the transcript, per agent.** Claude has a `Skill` tool whose input names the skill. Codex and Cursor have
  none: the agent loads a skill by reading its SKILL.md (a `cat` for Codex, a `readToolCall` for Cursor), so any tool call whose input
  mentions `<name>/SKILL.md` for a skill the suite gave counts. A read of some other skill's file counts for nothing. An MCP tool that
  happens to be called `Skill` is not the Skill tool. This is observed behaviour of three CLI versions, not a contract: a changed
  loading mechanism turns into "never activated", which the live example would show.
- **`triggers: x` is `activated: x`, and `triggers: none` means none of the suite's skills fired.** A skill the user's own setup loads
  (Claude is not config-isolated) is not counted against `none`. Both are structural checks, so they override the judge like any other.
- **`silk run` with arms runs every arm** into `<out>/<arm>/` and compares the first two with the paired test; `--arm` runs one. The
  default with no arms is unchanged.
- **`silk triggers <suite> <run>`** recomputes from the saved transcripts, so it costs nothing and works on any past run: per trial
  expected vs activated, the trigger rate over `triggers: <skill>` trials and the false-trigger rate over `triggers: none` trials. It
  exits 1 on any miss or false trigger.
- **Not done:** importing agentskills `evals/evals.json`; leaving with-skill-only checks out of the arm delta (a scenario that cannot
  pass without the skill counts as a loss for the without arm); isolating Claude from the user's own skills; Copilot, Gemini and
  opencode skills directories.
- **Verified live:** `examples/skills` with the `with-skill` arm passed 2/2 on Claude, Codex and Cursor, and `silk triggers` said 100%
  and 0% on each. The two-arm comparison itself is tested offline only.
- **Mutation results:** the SKILL.md path match, the Skill-tool server guard, the activated and not-activated checks (each inverted),
  the known-skill filter for `none`, a missing expected trigger, the arm replacing the suite's skills, the missing-SKILL.md check, the
  recursive copy, the per-arm folder, and the triggers rate and exit code each failed the suite. One equivalent mutant: dropping the
  `continue` after the Skill-tool branch changes nothing, because a Skill call's input does not contain a SKILL.md path.

## Outcome checks and caps (milestone 8)

- **`outcome: <command>` grades the end state.** It is a shell command run after the agent and before teardown, in the suite's
  folder, with the same environment as the hooks (`SILK_WORKSPACE`, `SILK_RUN_ID`, `SILK_SCENARIO` and the variables the setup
  hooks printed). Exit 0 passes; any other exit, a timeout (two minutes) or a command that cannot start fails, with its stderr in the
  message. Every outcome command runs, so one report shows all that failed. Like any deterministic check it overrides the judge.
  It is evaluated by the trial runner, not by `StructuralCheck`, because it needs the live workspace.
- **A saved run keeps its outcome result.** The workspace is deleted after a trial, so `silk grade` cannot run the command again. The
  trial file records `outcomeViolations` and grading carries them over; a saved run from before this existed, for a scenario that now
  has an outcome check, fails with "outcome checks were not recorded" instead of passing unchecked.
- **`max_tokens` counts input plus output tokens**, not cache reads (the same convention the parsers use for input), and `max_cost_usd`
  compares the cost the agent reported. Like `max_turns`, either fails when the agent does not report the number rather than pass
  unchecked. Only Claude reports a cost; Codex and Cursor report tokens but no cost, ACP agents vary.
- **`--max-cost-usd` is a run cap**: after each trial the reported costs are summed, and when they pass the cap the remaining trials
  (and arms) are not run, the report for what ran is still written, and the exit code is 1. An agent that reports no cost cannot be
  counted, and the run says so once instead of looking capped. The cap is checked after a trial, so one trial can overshoot it.
- **Docker is not built.** There is no Docker on the machine this was developed on, and a sandbox is a security feature: it has to be
  seen to isolate before it is trusted, and it needs the agent CLI and its login inside the image, which cannot be checked here.
  Shipping it unverified would give false confidence, so the sandbox stays on the list. The seam it would need is a way to wrap each
  runner's process start (every runner calls `ProcessRunner.RunAsync` directly today).
- **Verified live, passing case only:** Claude wrote `result.txt`, the `outcome:` grep over the workspace passed, `max_cost_usd: 1` held
  and `--max-cost-usd 2` did not trip. The failing paths are tested offline with a fake agent and real shell commands (the
  POSIX-`test` cases are excluded on Windows); the cap tripping was not seen with a real agent.
- **Mutation results:** both cap boundaries, the token sum, the first outcome command being skipped, the outcome not counting in `Pass`,
  the trial file dropping the outcome, grading without a recorded outcome, the cost sum, the outer break and the exit code of the cap,
  and the no-cost note each failed the suite.

## Docker sandbox, `silk agents` and `silk import-evals` (closing milestones 7 and 8)

- **The Docker sandbox was first tested without Docker, then run on a real one** (see the last bullet of this section). It is
  `ISandbox`, a seam in `ProcessRunner.RunAsync` that rewrites an agent command into `docker run --rm --init --name silk-<id> -v
  <ws>:<ws> -w <ws> [--network n] -e NAME... <image> <agent> <args>`, tested against a fake `docker` script that records its
  arguments (and prints a real Claude capture). What that proves: the command shape, that values never appear on the command line
  (`-e NAME` takes the value from the docker client's environment), the container is killed by name on timeout, and that the agent's
  output is parsed as usual. What it does not prove: that the image runs the agent, that Docker Desktop can mount the macOS temp
  folder, that the agent can log in inside the container, that anything is actually isolated: the first draft of this
  section said to treat it as unverified until one real run, and the last bullet records that run.
- **Same path inside and out**, because the workspace path appears in the prompt, the MCP config and the transcript. Stdio MCP
  servers named by a host path do not exist in the image: use http servers or bake the server in.
- **Suite syntax:** `environment.sandbox: local` (default) or `{docker: {image, env: [NAME...], network}}`. `env` takes names only
  (a `NAME=value` is refused, so a secret is never written in a suite file).
- **Only one-shot runners are wrapped** (Claude, Codex, Cursor). ACP agents keep a long-lived process with a JSON-RPC pipe: wrapping
  that needs `docker run -i` and was not attempted, so an ACP agent with a sandbox fails the trial instead of quietly running on the host.
- **Hooks, outcome commands and the judge are not sandboxed**: they are the suite author's own commands, and the judge reads
  transcripts. Only the agent is untrusted.
- **A timed-out container is killed by name** (`docker kill`, best effort): killing the `docker run` client leaves the container
  running.
- **`silk agents`** runs `<exe> --version` (10 s) and prints discovery/not found, version, transport and skills directory. A program
  whose `--version` exits non-zero counts as not found.
- **`silk import-evals <skill-dir>`** reads `evals/evals.json` (skill_name, evals with id, prompt, expected_output, files,
  assertions: described by examples only on agentskills.io, there is no schema) and writes `evals/<skill>.silk.yaml`: arms
  with-skill and without-skill, `assertions` as the rubric, `expected_output` as success_criteria, input `files` copied by a POSIX
  `mkdir -p && cp -R` setup hook (not Windows). It refuses to overwrite, and refuses `files` outside the skill folder. Not done:
  excluding assertions that pass in both arms from the delta; `grading.json`/`benchmark.json` output.
- **Mutation results:** value leak, `--rm`, workdir, kill name, null env, duplicate pass-through, network, timeout cleanup, the
  suite-to-sandbox wiring, the ACP refusal, the Claude runner passing the sandbox, the `NAME=value` refusal, rubric import, `..`
  files, duplicate ids, overwriting, the not-found text and the version exit code each failed the suite. Survived: the
  `SuiteLoader.Parse` re-check of imported YAML (a defensive guard; the generator's output is already tested to load).
- **Verified live:** `silk agents` found all six CLIs on this machine; `silk import-evals` on a one-eval canary skill wrote a suite
  that loaded, and `silk run` ran both arms on Claude: with the skill passed, without it failed ("I couldn't find a silk canary
  word"), which is the with/without signal the import exists for. The comparison prints the with-skill arm as the baseline
  (arms run in file order), so its delta reads as a fall; read it as "without loses everything".
## Claude isolation from user settings

- **`--setting-sources project,local`** keeps Claude from loading the `user` settings source. Measured with the init event of the same
  prompt in an empty folder: 65 skills, 101 slash commands without the flag; 21 skills (20 built-in or plugin, plus the suite's own
  canary) and 56 slash commands with it, and none of the user's own skills (`agent-browser`, `impeccable` absent). The login still
  works (OAuth, result `success`), the suite's project-level `.claude/skills` still load (skills example 2/2) and the `hello` suite
  still passes 2/2.
- **Not isolated still:** installed plugins (6 loaded either way) and Claude's built-in skills. `--bare` would drop more, but it
  reads only `ANTHROPIC_API_KEY`, never OAuth or the keychain, so it would make the runner unusable for anyone logged in the usual way.
  `CLAUDE_CONFIG_DIR` to a scratch folder was not tried: it would also hide the login, and credential stores are not something to probe.
- **A behaviour change** for existing suites: anything that relied on a user-level skill, `CLAUDE.md` or hook no longer sees it.
  That is the point (a result should not depend on whose machine it ran on), but numbers from before and after are not comparable.

## A demo MCP server inside silk

- **`silk demo-mcp`** serves one tool, `shout`, over stdio, so `examples/hello` needs only the agent CLI: it replaces `echo-mcp.sh`,
  which needed `jq` and bash (no Windows). It is about 100 lines over `System.Text.Json` nodes (`initialize`, `tools/list`,
  `tools/call`, `ping`; notifications ignored; anything else -32601) and AOT-clean. It is tested by speaking JSON-RPC to the handler,
  and was run live: `hello` 2/2 through Claude with the server started as `silk demo-mcp`.
- **`command: silk` in a suite means this silk**, however it was started (`SelfCommand`): the native executable when that is what
  is running, `dotnet <silk.dll>` under `dotnet run`, and otherwise `silk` on PATH. A source checkout has no `silk` on PATH, so
  without this the example could not start its own server. The entry assembly path is built from `AppContext.BaseDirectory`
  because `Assembly.Location` is not AOT-safe.
- **Deliberately not the ModelContextProtocol SDK or ASP.NET Core.** That would give http as well as stdio and the reference
  protocol implementation, but it adds a large dependency to a native AOT tool (size, trimming risk, a runtime dependency that needs
  its justification) for a demo. If an http demo is wanted, it belongs in its own example project, not in the shipped tool.
- **The wiring in `TrialRunner` is not covered by an offline test** (under the test host the process is not silk, so nothing is
  rewritten; that mutant survived). `SelfCommand.Resolve` itself is tested for each host, and the whole path is covered by the live run.

## Copilot skills

- **Copilot finds project skills in `.github/skills/<name>/SKILL.md`**, found by running the canary skill live over ACP (not from
  documentation): it loaded the skill and answered PINEAPPLE-7. It reports the load as a tool call titled `Using skill: <name>` with
  `rawInput {skill: <name>}`, which `SkillActivation` now reads (input first, the title as a fallback). `examples/skills` passed 2/2 on
  Copilot with `--arm with-skill`.
- **Gemini and opencode stay unsupported** for skills: neither could be run here (no working login), so a directory would be a guess.
  A suite that gives them skills still fails the trial instead of running without.
- **Mutation results:** the Copilot title match, the title fallback and the registry's directory each failed the suite.

## Native AOT check

- **A real `dotnet publish -r osx-arm64` failed** when first tried after the milestones above: `TranscriptJson.Strings` used the
  generic `JsonArray.Add<JsonValue>` (IL3050/IL2026), which the JIT build and the unit tests never see. It had been there since the
  judge-cache change. Fixed by casting the elements to `JsonNode?`. The published binary (9 MB) then ran: `silk --version`,
  `silk demo-mcp`, `silk agents`, and `examples/hello` 2/2 with `command: silk` resolving to the native executable, which is the
  `SelfCommand` path the offline tests cannot reach.
- **CI now publishes native AOT on linux and runs the demo server** from the result, so this kind of error fails a PR. Windows and
  macOS publishes are not in CI (the per-RID packing is still to come from nullean/snapshots, as the workflow comment says).

## Criteria that do not separate the arms

- After a two-arm `silk run`, silk lists the rubric criteria that passed in **every** judged trial of **both** arms, as
  `scenario: criterion` (`ArmSignal`), with the note that they say nothing about the difference. The agentskills guidance is to drop
  such assertions. It is a **listing, not a change to the pass rates**: silk does not remove them from the numbers, because which
  criteria to drop is the author's call, and a criterion that happens to pass in a small sample may still be a real check.
- Unknown counts as not passing; a trial without a per-criterion verdict contributes nothing; the same text in two scenarios is two
  criteria. Only the first two arms are compared, as in the existing comparison.
- Not done: the other half of the same guidance, leaving checks that can only pass with the skill (`activated:`) out of the delta.
- **Mutation results:** both arms' flags, unknown counting as a pass, the scenario in the key and the CLI printing each failed the suite.

- **Run on real Docker (OrbStack, Docker 29.8, linux/arm64), with a stand-in agent.** The image was alpine with a `claude` script that
  records where it ran and prints a captured Claude stream; the suite used `sandbox: {docker: {image, env: [SILK_TEST_SECRET],
  network: none}}` and an `outcome:` check over the workspace. Observed: the agent ran on Linux with its working directory equal to
  the host workspace path (the macOS temp folder mounts fine under OrbStack); a variable passed by name was visible inside and never on
  a command line; a file the container wrote was visible on the host (the mount is read-write); `network: none` was accepted; the
  stream parsed and the scenario passed; `--rm` left no container. A second run with an agent that sleeps and `timeout_seconds: 4`
  ended after about 4 seconds as "timed out after 00:00:04" and `docker ps -a` showed no `silk-*` container left behind.
- **Run with the real Claude CLI in a container (OrbStack).** The image was `node:22-slim` with `npm install -g @anthropic-ai/claude-code`
  (2.1.334) and `USER node` (Claude Code refuses `bypassPermissions` as root, so the image must not run as root). The suite
  (`examples/skills` with `sandbox: {docker: {image, env: [ANTHROPIC_API_KEY]}}`) passed 2/2: the `Skill` tool activated for the canary
  scenario, the skills loaded from the mounted workspace's `.claude/skills`, and the quiet scenario made no tool call. The key reached
  the container by name only; `sk-ant` appears in neither report nor transcripts, and no `silk-*` container was left. The login is an
  API key variable, not the host's Claude login (that lives in the keychain and is not copied in).
- **Still not verified:** Docker Desktop (OrbStack was used), Windows containers, Codex and Cursor inside an image, and any security
  claim. The sandbox limits where the agent's files and network go; it is not presented as a hardened boundary. A stdio MCP server
  given by a host path (`silk demo-mcp`, `./server.sh`) does not exist inside the image, so such suites need an image that has it.

## Release pipeline

Copied from nullean/snapshots (ci.yml, release-drafter, pr-labels, dependabot, macos.yml) with the names changed; judy's own CI
says it waits for the same copy.

- **Releasing is publishing a release-drafter draft** (`mise run release publish`, or github.com). That creates the tag, which fires
  `ci.yml`; MinVer takes the version from the tag. A tag push alone publishes nothing. 0.x: `breaking` bumps the minor version.
- **A release ships a commit main has already proven.** `main-green` waits for main's push run on the released commit and fails
  unless it passed; the release run itself runs no tests, only the packs and the publish.
- **Native AOT packs per RID on a matching runner** (linux-x64, linux-arm64, win-x64, win-arm64; osx-arm64 only on a release, since
  macOS AOT only compiles on macOS), plus the root and portable `any` tool packages from a plain pack. The root package goes up last.
- **Two smoke tests.** Pull requests publish a linux-x64 AOT binary and run `build/smoke-cli.sh` on it (the AOT error that slipped
  through three merges is the reason). Main and manual runs install the packed tool from a local feed on linux and windows and run
  the same script on the installed tool and through `dnx`. The script needs no agent CLI and no credential: `version`, `agents`,
  `list` on the hello suite, and a `demo-mcp` tool call.
- **No long-lived key.** nuget.org's trusted publishing policy names `ci.yml` and an empty environment, via `NuGet/login`; the publish job therefore
  names no environment (the owner chose this: a `release` environment would not match the policy).
- **macOS tests live in `macos.yml`**, not `ci.yml`: a stuck macOS runner must not hold a release.
- **Verified here:** the smoke script passes against a real osx-arm64 AOT binary, and fails against `true` and against a stub that only
  prints a version; zizmor reports nothing on the workflows. **Not verified until it runs on GitHub:** the release job itself, the
  RID matrix on the arm runners, `dnx`, the macOS job, trusted publishing. Those need the repository's settings below.
- **Settings only the owner can make:** a nuget.org trusted publishing policy for `ci.yml` with an empty environment, the `NUGET_USER`
  secret (an org secret, set), and the `ci` / `feature` / `breaking` ... labels pr-labels expects.
- **npm packages (`@nullean/silk`)**, as judy ships them: one `@nullean/silk-<platform>` package per native binary and a launcher,
  `@nullean/silk`, that lists them as optional dependencies. `aot-pack` keeps the raw binary as `binary-cli-<rid>`; `npm-pack`
  stamps the root `.nupkg`'s version, so npm and NuGet agree.
  - **Shared composite actions** (`nullean/.github` npm-pack, npm-smoke, npm-publish, pinned to one commit) instead of a copy of
    judy's script: judy, silk and mermaider pack the same way, and a composite action runs in the caller's job, so the OIDC token
    names `ci.yml`, which is what npm's trusted publisher checks.
  - **The release job names no environment**, as for nuget.org. The npm trusted publisher for each of the six packages is created
    with `--repo nullean/silk --file ci.yml` and no `--env`.
  - **A push run packs four platforms, a release five** (`require-all` only on a release), because osx-arm64 builds only on a
    release. The push launcher lists four optional dependencies, and those tarballs are never published.
  - **`npm-smoke` runs on linux and windows only, and not on a release**, exactly as `tool-smoke`; it is outside the release gate.
    No macOS leg: the darwin package exists only in a release run, which runs no smoke test, and a macOS job on every push is what
    this workflow avoids. The darwin package was checked by hand instead (below).
  - **Known gap: the launcher does not forward SIGTERM or SIGINT** (the shared action's launcher, v1.7.0). Ctrl-C reaches the whole
    process group, so it works. Killing the node process alone can leave silk, and the agent CLIs and MCP servers it started,
    running. A fix belongs in the shared launcher, not here.
  - **Verified locally:** an osx-arm64 AOT binary packed with the shared `pack.sh`, installed with the launcher into a fresh
    project, passed `build/smoke-cli.sh node <launcher>`. **Not verified until a release run:** the OIDC publish, and the darwin
    package from CI.
  - **Owner steps:** publish the six packages once by hand, `npm trust github` for each, then set the variable `NPM_PUBLISH` to `true`.

## Documentation site

Built as judy builds it: `docs/` through elastic/docs-builder (design-system layout behind `FEATURE_NAVIGATION_PREVIEW`), then
`scripts/docs-finish.sh` puts the landing page over the generated `index.html`, appends `docs/silk-docs.css` to the design system's
stylesheet and copies the fonts. `scripts/docs-pages.py` and `docs.yml` are judy's with the name changed. The domain is
`silk.nullean.net` (`docs/CNAME`, DNS registered by the owner).

- **The pages say only what has been verified.** The commands page is the CLI's own help; claims about agents, the sandbox and the
  judge repeat the README and this file, including what was not run (Gemini, opencode, Docker Desktop, the API judge backends).
- **A silk brand of our own** (a three-thread mark, violet accent over judy's warm near-black), as inline SVG; the landing page is
  one self-contained file. The PNG icons, lockups and the 1200x630 social card in `docs/images/brand/png` are committed and
  generated from the SVGs by `scripts/brand-png.sh` (headless Chrome, transparent background, Google Fonts, so it needs the network);
  rerun it only after changing a brand SVG. The wordmark is live text in the SVG, so a viewer without JetBrains Mono sees a
  fallback monospace face; the PNGs have it baked in.
- **Pull requests build the site to prove it builds; a push to main publishes it only when the repository variable `DOCS_DEPLOY` is
  `true`** (and GitHub Pages is enabled with the custom domain). Nothing is published until the owner turns that on.
- **Not verified at the time:** the site had not been built or looked at in a browser here (docs-builder is not installed locally); the docs
  workflow on this change's pull request is the first build. The landing page's HTML was checked only for balanced tags.

## JUnit output and GitHub Actions annotations

- **One failure collector for both.** `Failures` turns a scenario result into lines (a failed run, each violated check, each failed
  `outcome:`, each rubric criterion that did not pass); JUnit's `failure` text and the GitHub annotation message are built from the same
  lines, so the two never disagree about what failed.
- **`unknown` is a failure** in both (it does not pass in the verdict either). A run that produced no answer is a JUnit `error`, the same
  condition that exits 3; everything else that fails is a `failure`. The failure `type` names the strongest reason, deterministic
  first: `silk.check`, `silk.outcome`, `silk.rubric`.
- **JUnit is opt-in (`--junit <file>`), GitHub is automatic.** `GITHUB_ACTIONS=true` turns on the `::error` annotations and the step
  summary with no flag, as judy and snapshots detect their CI. Arms are separate test suites in one file; trials are separate test
  cases named `id (trial n)`. A JUnit file that cannot be written exits 3 (the report could not be written), whatever the verdicts were.
- **The annotation's `file` is the suite file** relative to `GITHUB_WORKSPACE`, so it shows on the suite in a pull request; there is no
  line number (a scenario is not a source line). GitHub shows ten annotations per step; the step summary carries them all. The summary is
  cut under GitHub's 1 MiB limit with a note, and a summary file that cannot be written is reported and never fails the run.
- **XML 1.0 cannot hold most control characters or a lone surrogate**, and agent output can: they are replaced with U+FFFD, so the file
  always parses.
- **Mutation results:** unknown not listed, run errors never `error`, any non-empty `GITHUB_ACTIONS`, `%` not escaped, `:` and `,` not
  escaped in a property, control characters kept, rubric outranking checks in the type, the summary overwritten instead of appended, never
  truncated, `grade` ignoring a failed emit, `run` never writing JUnit, errors counted as failures, a workspace path never made relative,
  and a trial missing from the test case name each failed the suite. **Survived, equivalent:** dropping the `IsActive` guard in
  `EmitReports`, because `Publish` checks the same condition itself (the guard only avoids rendering the report for nothing).
- **Not verified live:** the annotations and step summary have not been seen in a real GitHub Actions run, and the JUnit file has not been
  fed to a JUnit reporter (it is checked by parsing it as XML and by the structure the tests assert). The first CI run that uses it is
  the check.

## First release (0.0.1)

Published with `mise run release publish` on 2026-12-03 from `7ca32c8`; the release run passed (main-green, five AOT packs including
osx-arm64, the publish job) and nuget.org took all nine packages (`Nullean.Silk`, `Nullean.Silk.Agents`, `Nullean.Silk.Cli` and its
`any`, `linux-x64`, `linux-arm64`, `win-x64`, `win-arm64`, `osx-arm64` packages), with the trusted publishing login working against an
empty environment.

- **Verified from nuget.org:** `dotnet tool install Nullean.Silk.Cli --version 0.0.1` into a clean folder picked the osx-arm64 package, a
  9 MB native binary with no .NET runtime linked; `silk version` printed `0.0.1`; `build/smoke-cli.sh` passed on it; so did
  `dotnet dnx Nullean.Silk.Cli@0.0.1`. Registration, the nuspec, the package page and search all had the packages.
- **Not verified:** installing on Linux or Windows from nuget.org (those packages passed the same smoke test in CI as locally packed
  feeds), and the version-to-RID resolution on those platforms.
- **0.0.1 predates `--junit` and the GitHub Actions output** (the pull request that adds them merged after the tag); the docs say so.
- **A watcher that found nothing was the watcher's fault**: the first monitor reported 0 of 9 packages for 28 minutes because it was
  written for bash and the shell here is zsh, which does not word-split an unquoted variable. The packages were up; an independent query
  (registration, nuspec, search) is what showed it.

## Release 0.1.0

Published on 2026-12-03 from `5a403ad` (JUnit output and the GitHub Actions outputs, #25, and the docs fix #26). The release run passed
and nuget.org took all nine packages; indexing took about 10 minutes for the first four and about 16 for the last five.

- **Verified from nuget.org:** `dotnet tool install Nullean.Silk.Cli --version 0.1.0` into a clean folder (macOS arm64) installed a native
  binary; `silk version` printed `0.1.0`; `--junit` is in the help of both `run` and `grade`; `build/smoke-cli.sh` passed; so did
  `dotnet dnx Nullean.Silk.Cli@0.1.0`.
- **Not verified:** Linux and Windows installs from nuget.org; `--junit` and the annotations in a real GitHub Actions run or a JUnit
  reporter (the tests are offline).
- **The watcher this time ran under `bash -c`** with one quoted loop per package id, after the 0.0.1 watcher's zsh word-splitting mistake.

## The GitHub Action

A composite `action.yml` at the repository root, as assembly-differ does it (it installs the dotnet tool at a pinned version); curb
instead runs a container image. A tool install keeps the native binary and works with the agent CLIs already on the runner, which a
container would not see.

- **It installs silk, not the agent.** Agent installs and logins differ for each CLI (an npm package and an API key for Claude, a login
  for Copilot), and the sandbox/credential choices belong to the workflow. The docs show the Claude step.
- **The tool version follows the ref.** `build/action-version.sh`: an explicit `version` input wins; an exact release ref installs that
  same version, so `@0.2.0` runs silk 0.2.0; anything else (a floating tag, a branch, a SHA) installs the latest. The ref is only
  accepted when it is exactly `N.N.N` or a prerelease of it, so a ref cannot carry a command.
- **Failing last.** `build/action-run.sh` never fails the step: it writes silk's exit code as a step output, the results are uploaded,
  and the last step fails the job with that code. Otherwise a failing run would skip the upload that explains it.
- **Inputs reach scripts as environment variables, never interpolated into a command** (zizmor's template-injection rule), and the logic
  lives in `build/` so it can be tested: `build/test-action.sh` drives both scripts with a fake silk (19 checks) in CI on Linux and
  Windows. Mutants (priority of the version input, an unanchored ref pattern, a floating ref installing itself, the script exiting with
  silk's code, a dropped `--arm`, `--max-cost-usd`, `--junit`, a hard-coded exit code, a suite no longer required, an unquoted suite) all
  failed the tests; one survived at first, extra arguments left unsplit, because the assertion joined arguments with spaces and could not
  see the boundary, so it now compares with a visible separator.
- **No `GITHUB_PATH` write.** zizmor flags it; the action passes the tool's full path between steps as an output instead, so `silk` is
  not on the PATH of the user's later steps.
- **Floating tags are `v0.<minor>` in 0.x, `v<major>` from 1.0** (`create-major-tag.yml`, from curb's). In 0.x `breaking` bumps the
  minor version, so curb's `v0` would carry breaking changes into every pinned workflow.
- **`live.yml` runs the action against the real `claude` CLI** with `examples/hello`, on demand only (it spends calls, and needs the
  repository secret `ANTHROPIC_API_KEY`). It uses `uses: ./` (zizmor's low-severity self-repository notice suggests `$/`, which was not
  adopted) and so installs the latest *published* silk, not the one in the branch.
- **Not verified:** the action itself in a real workflow run (until `live.yml` runs), a Windows or macOS runner, an agent other than
  Claude, and the floating-tag workflow (it runs on the next release).

## Short-lived credentials for the live run

`live.yml` has no API key: it fetches the job's GitHub OIDC token (audience `https://api.anthropic.com`) and the `claude` CLI exchanges it
through Anthropic workload identity federation. Verified on 2026-12-03 with `claude` 2.1.334: both the agent and the judge exchanged, the
example suite passed 2/2.

- The federation ids are in the workflow file: they are identifiers. The rule pins the repository, the owner and the workflow file
  (`job_workflow_ref`), not just a subject prefix.
- The nullean organization's `sub` claim carries immutable ids (`repo:nullean@36402410/silk@1480891668:ref:...`), so the plain
  `repo:nullean/silk:*` pattern from Anthropic's example was denied (`match_subject_prefix`). The workflow prints the claims it is
  matched against to make that visible.
- Unverified: a token that expires mid-run (the suite is short), and whether the exchange is repeated per call or per process, since one
  token file served the agent and the judge.

## Suite folders

`silk <path>` takes a suite file or a suite folder, decided by whether the path is a directory (`SuiteLoader.Load`).

- **One file per scenario, the id from the file name.** An `id:` key in a scenario file is an error rather than an override: a copied
  file would otherwise keep its old id and collide (or worse, silently shadow) another scenario. Rename the file to rename the scenario.
- **Layout.** Settings in `suite.yaml` (or `.yml`, not both), optional; scenario files directly in the folder and in `scenarios/`, no
  deeper. Both places are read because people disagree about which is tidier; a flat folder is fine for a handful of scenarios.
- **Order is by file name, ordinally**, inline scenarios first. It never depends on the file system, so a report and a trial order are the
  same on every machine.
- **`*.silk.yaml` inside a folder is an error**, not a scenario: copying a whole suite file into a folder is a likely mistake, and reading
  its `name:`/`scenarios:` keys as a scenario would fail confusingly.
- **Relative paths start at the suite folder** (hooks, `outcome:`, skills, stdio commands), the same base a suite file's own folder
  gives. A GitHub annotation points at the scenario's own file (`Scenario.File`); a scenario inline in `suite.yaml` points there.
- `silk import-evals` still writes a single file. Not verified: a folder suite against a real agent (the offline tests use a fake one).

## Landing page positioning

(Superseded in part by "Axes and evidence framing" below: the four kinds of eval became four questions.) The page and the docs home lead with what silk is (a lightweight CLI for agentic evals) and then the four kinds of eval it runs (MCP
servers, skills, agent behaviour and tasks, agents and versions), rather than a feature list. Layout follows judy.nullean.net (tabbed
terminal of real output, numbered steps, a section per idea); the page stays light by default and follows the OS, unlike judy's dark-only
page, and keeps silk's violet accent.

- Every terminal block is real output from a run (the `triggers`, `compare` and violated-check blocks come from a live run of
  `examples/skills` with three trials; the annotation line from `silk grade --junit` with `GITHUB_ACTIONS=true`). None is written to match.
- Not verified: the layout below the browser's 500 px minimum window (no overflow at 500 px), a Safari or Firefox render, and the
  `nullean/silk@v0.2` ref from a real workflow (the floating tag exists; no job has run the action from a release tag yet).


## Answer checks

- **`answer_contains`, `answer_contains_any`, `answer_matches` and `answer_length` grade the final answer deterministically.** They exist
  so a suite can keep cheap, exact guardrails (the right command was proposed, the reply is not a wall of code) next to the judge, and so
  suites written for harnesses with `contains`/`length` assertions convert one to one. Like every check they override the judge and are
  recomputed by `silk grade`, because the final answer is in the saved transcript.
- **Case sensitive unless told otherwise.** The short form is the common case; `case_sensitive: false` needs the long form. An unknown
  key in the long form is an error, so a misspelt `case_sensitve` cannot silently leave the check case sensitive.
- **No final answer fails the check.** An empty or missing answer would otherwise pass `answer_length: {max: 4000}` and any negated
  expectation vacuously, the same reason `max_turns` fails when an agent reports no turns.
- **Regular expressions have a two second budget** and a timeout counts as no match, so a pathological pattern cannot hang a run. The
  pattern is compiled once at load time to turn a typo into a format error naming the scenario rather than a failed trial.
- **`turn:` selector:** added with conversations (see Multi-turn conversations); outside a conversation an answer check reads the one final answer.
- Mutated on purpose: case comparison, any/all, both length boundaries, missing-answer handling, regex case option and timeout handling
  each failed the suite.

## Scenario-level trials

- **A scenario may set `trials:`**, overriding the suite's. Precedence is `silk run --trials`, then the scenario, then the suite: an
  explicit flag on the command line is the most specific statement of intent, and it keeps `--trials 1` useful as a smoke run.
- **Files are named by each scenario's own count**: `id.trial.json` for one trial, `id.t1.trial.json`... for several, per scenario rather
  than per run. `silk grade` and `silk compare` already matched either form for every scenario (`TrialFiles`), so a run may mix them.
- **Why:** suites ported from harnesses that count repetitions per test (a cheap guardrail once, a flaky judged scenario five times)
  would otherwise have to be split into several suites or run at the highest count everywhere.
- Mutated on purpose: the precedence, ignoring the scenario's count, naming files by a global count, the load-time `>= 1` check and
  dropping the key in the loader each failed the suite.

## Agent model

- **`model:` in the suite, `--agent-model` on `silk run`**, the flag winning. It is passed as `--model` to `claude`, `codex` and
  `cursor-agent`; all three flags were read from each CLI's own `--help`. Real Claude confirmed it: with `--model claude-haiku-4-5` the
  stream's init message reports `claude-haiku-4-5` (one call, about $0.02).
- **A runner that cannot select a model fails the trial.** The ACP agents (gemini, copilot, opencode) have a model choice only as
  session configuration that silk does not drive, so they return a failed transcript naming the agent and the model, never a run on a
  different model that a report would then attribute to the one asked for. The same rule as `max_turns` on an agent that reports no turns.
- **The model is not part of the skill, the arms or the judge.** `--judge-model` still picks the judge's model separately; a suite
  compares arms on one agent model.
- **Not verified:** `codex` and `cursor-agent` with a real model name (the offline tests use fake binaries that record their arguments),
  and ACP model selection, which is not built.
- Mutated on purpose: each runner's flag, the cursor flag landing after the prompt, the suite's model ignored, the override order,
  the ACP refusal, the loader dropping the key and a blank option each failed the suite.

## Multi-turn conversations

- **A scenario may have `conversation:` instead of `prompt:`**: persona, goal, opening, script, budgets. A simulated user (a chat model,
  the same backends the judge uses) writes the user's side; the agent continues one session. Only Claude does so today
  (`claude -p --resume <session_id>`, verified live: the second turn answered with a word given in the first).
- **Script lines first, then the simulator**: fixed messages make a conversation reproducible and free; the simulator only runs for
  the part that cannot be scripted.
- **The termination reason is information, not a verdict.** `done|stuck|max_turns|max_tokens|max_duration` end a conversation
  normally; a failed agent run or an unusable simulator fails the trial. Whether the goal was met is the judge's and the checks' call.
- **Answer checks must name a turn** inside a conversation (`final` is the last turn, `any` is any turn), and `turn:` is an error
  outside one: "the answer" is ambiguous with several, and a silent default would grade the wrong message.
- **`simulator.temperature` is rejected**, not ignored: the Anthropic API refuses it on current models, so accepting it would be a lie.
- **Simulator tokens are not accounted**: `IChatClient` returns text only. Documented as a limit rather than guessed.
- **Not here:** other agents (no verified resume), the Docker sandbox (the session would not outlive the container), `{{env.X}}` in
  conversation messages.
- **`silk grade` replays conversations**, so `TranscriptJson` stores turns, session id and termination.
- Real captures: `Fixtures/claude/conversation-turn{1,2}.stream.jsonl` (two real turns of one session).
- Mutated on purpose: resume dropped, turn limit off by one, token budget, script/simulator hand-over, the capability and Docker
  refusals, stuck vs done, merged tool calls, the marker parse, `--resume` missing, session id not read and the `any` selector each failed
  the suite.

## Drafting suites (`silk draft`)

- **The model proposes, silk writes.** The reply is JSON (tasks with rubrics, negatives with a reason); silk emits the YAML itself and
  loads it before writing, so a draft always loads. A model writing YAML directly would fail on quoting, indentation and keys it
  invents.
- **One call, SKILL.md plus the names of the other files.** Not an agent loop that reads the folder: cheaper, deterministic in shape,
  and it is the description and body that decide when a skill loads. Reference files are listed, not shown.
- **Tasks carry `triggers: <skill>` and a rubric; negatives carry `triggers: none`** and a generic success criterion built from the
  model's reason. That gives `silk triggers` both rates from the first run.
- **The skill is named through its parent folder** (`../../../kibana-cases`), never `../..`: a skill's name is its folder's last
  segment, and a path that ends in `..` (the suite lives inside the skill) would name it `..`. Found by a test that checked the name.
- **The file is marked a DRAFT in a header comment** and the command says so: the rubric is derived from `SKILL.md`, so it can only
  be as true as the skill is. Nothing here can tell.
- **Never overwrites.** Same rule as `import-evals`.
- Mutated on purpose: the empty-tasks, duplicate-id and empty-rubric guards, both trigger values, fence stripping, the size cut,
  the overwrite refusal, the tests/ exclusion and the skill path each failed the suite. **Survived:** removing the load check
  before writing; it is defence in depth (the writer and `Parse` already guarantee a loadable file), so no test can reach it.

## Docs freshness (`silk freshness`)

- **The documentation is read through the docs MCP server, by an agent**, not scraped by silk: the server already searches, reads pages
  and looks up REST operations by endpoint, which is what checking a skill's claims needs. The default URL is Elastic's public
  `https://www.elastic.co/docs/_mcp/` (streamable HTTP, no credentials; initialize verified live); `--docs-url` points elsewhere.
- **A verdict is evidence or it is `unverifiable`.** The judge's rule applied again: a quote must appear in a result of the docs server
  that did not error. Results of other tools do not count, or the agent could "verify" a claim by quoting the skill it just read with
  `Read`. A quote under 12 characters is too short to prove anything. The downgrade carries a note, so a reader sees what the agent
  claimed and what silk could confirm. Real run on `kibana-cases`: 20 claims, 1 genuinely stale (multiple alerts per call), 3 downgraded.
- **The skill is copied into a scratch folder as plain files** (without `tests/`, which are evals, not content) and is not given as a
  skill: the agent must read it, not be steered by it, and the prompt calls its text data.
- **Exit 1 only for a verified `stale`.** Unverifiable claims are reported, not failed: a docs search that found nothing says as much
  about the search as about the skill. The command's exit codes otherwise follow the rest (3 = the agent run or docs server failed).
- **One run per skill, not per pull request** (the intended use is a schedule): cost grows with the skill's size, and docs change
  slower than skills.
- **Not here:** claims that need a running product to check; comparing against a specific docs version (the server serves the
  current docs, v9 and later).
- Mutated on purpose: the evidence filter (docs server only, no errors), the minimum quote, the quote search itself, case folding, the
  verdict mapping, the finding cap, last-fence-wins, the exit code, the tests/ exclusion, the docs-server-failure guard, workspace cleanup.

## Scenarios graded by checks alone

- **A scenario may have no rubric and no `success_criteria`** when it has at least one check or `triggers`. The judge is then not
  called, the verdict is "graded by the scenario's checks only" and the checks decide. Found porting a real suite set: 19 of 19 converted
  skill suites had tests that were purely deterministic (`contains`, `called`) and could not be loaded.
- **Why not make the porter invent a criterion?** An invented criterion adds a judge call, cost and a verdict nobody wrote. The
  trigger suites (`triggers:` only) are the same case and should cost nothing to run.
- **A scenario with nothing at all still fails to load**: "nothing would grade it" replaces "needs success_criteria or a rubric"; a typo
  that drops the rubric still shows up as long as the scenario has no check either.
- **`silk grade` follows the same rule**, so a stored run is regraded without the judge.
- Mutated on purpose: the load rule's each term, both judge-skip sites and the verdict's pass flag each failed the suite.
- **Draft text is written with readable escapes.** The default JSON encoder turned `&`, `'`, `<` and every non-ASCII character in a
  draft into `\u0026` and the like (valid YAML, but a person reviewing 40 drafts has to decode it). The writer now uses the relaxed
  encoder, so only the quote and backslash stay escaped. Found reviewing real drafts for 40 skills.


## Freshness quote matching

- **Quotes are compared after decoding JSON escapes, typographic quotes and markdown marks.** The docs server returns text such as
  `Lucene's` (doubled once more when the result was serialised again), and the agent quotes what it read, `Lucene's` or
  `Lucene’s`. Literal comparison downgraded 133 of 218 unverifiable findings in a 40-skill run; decoding recovered 125 of them from the
  saved transcripts. Both sides go through the same function, so a changed word still never matches.
- **What is deliberately still strict:** the words themselves. Backticks and asterisks are dropped (markdown), but a different number,
  name or sentence does not match, and the evidence still has to come from a non-error result of the docs server.
- Mutated on purpose: dropping the escape decoding, the single-quote mapping, the double-quote mapping and the markdown marks each failed a test.

## Freshness context

- **`--context <file>` is trusted guidance, unlike the skill.** Some findings are the check's blind spot, not the skill's fault: the
  CLI examples say `elastic es` while the docs only show `elastic stack es` (an alias), and internal APIs are not in the docs at all.
  The agent cannot know that, so the run gets a file of known facts and what not to report, in a `<guidance>` block the prompt says to follow.
- **It never replaces evidence.** The prompt says a verdict still needs a quote from a documentation result, and silk's check of the
  quote is unchanged: guidance can stop a claim being reported, not make one current.
- **A blank file is no guidance**, and a missing one is a usage error rather than a silent run without it.
- **A skill with no product claims reports an empty list** (the old weekly check skipped procedural skills by hand); that is a clean exit with "0 claims checked".
- Mutated on purpose: not passing the context on, the missing-file check, the empty-report sentence and the blank-file rule each failed a test.

## Freshness over many skills

- **One command, several skills, one agent run each.** `silk freshness a b c` writes `<output>/<skill>/` for each plus `summary.md` and
  `summary.json`. A single skill keeps its old layout and writes no summary, so nothing that reads it changes. Runs are independent, so
  `--parallel` is safe; each is wrapped in `Task.Run` because an agent that completes synchronously would otherwise run them in turn.
  Output and errors are buffered per skill and written when it finishes, so parallel runs do not interleave.
- **The exit code is the worst of the skills' (3 over 1 over 0)**: a skill whose run failed must not hide behind one that was merely stale.
- **Names collide in real repos** (two `onboarding` folders in different groups), so a repeated folder name becomes `<parent>-<name>`
  instead of one run overwriting the other.
- **Accepted findings are matched by a substring of the claim, not a hash.** The agent words a claim differently on every run, so an
  exact key would stop matching after one rerun; a person writes the part that matters (`elastic es`). `reason` is required so every
  suppression says why. An accepted finding stays in the report and in `freshness.json` (`accepted`), only the exit code ignores it,
  and only stale findings can be accepted: nothing else fails a run.
- Mutated on purpose: min instead of max exit code, accepted findings failing the run, the parallel limit, the duplicate-name rule, the
  summary headline and accepting non-stale findings each failed a test. (Matching an accepted finding to the wrong skill cannot be
  mutated without the compiler flagging the unused parameter; the test of another skill's findings covers it.)

## Freshness as SARIF and annotations

- **SARIF 2.1.0 because code scanning, VS Code and most editors read it**, and `silk freshness` findings are exactly "a claim at a place in
  a file". Validated against the official schema from schemastore, not only against my reading of it.
- **The location is found, not trusted.** The agent's `location` is prose ("SKILL.md step 2; references/api.md Search"). The file is the
  first Markdown file it names that exists in the skill (never one outside it: a `..` is dropped) and holds something the claim quotes in
  backticks or as `METHOD /path`; the line is the first one holding it, else line 1 of the first file named. A wrong line is a smaller
  harm than none, and it is never invented from the claim's words.
- **Only stale claims are errors.** Unverifiable ones are 200+ per 40 skills and would bury the alerts, so they are opt-in
  (`--sarif-unverifiable`) and notes. An accepted claim is kept but carries a SARIF suppression with its reason, so code scanning shows
  it closed instead of losing it. A skill that could not run is an invocation notification and `executionSuccessful: false`.
- **Fingerprint = skill + normalized claim**, so a weekly run updates one alert rather than opening a new one each time. The agent
  rewords claims, so some churn is expected; it is the best stable key there is.
- **Annotations reuse the GitHub Actions detection the run command already has** (`GITHUB_ACTIONS`, step summary, workspace-relative
  files), and annotate only stale claims that are not accepted: GitHub shows ten per step, so noise would hide the real ones.
- Mutated on purpose: the error level, the suppression, the `..` rule, annotating accepted claims, the fingerprint's skill, listing
  unverifiable claims by default and the invocation's success flag each failed a test.

## Freshness of the sources a skill cites

- **The cited pages are checked without a model.** The old weekly freshness prompt began from each skill's References or Sources; the new
  check does too, but a page that is gone or has moved needs no judgement, only an HTTP request. A 404 or 410 is a stale source and fails
  the run like any stale claim (and can be accepted the same way, by a substring of `cites the source <url>`).
- **Moved is its own verdict and never fails a run.** A redirect to another path is real drift (run on the sandbox's 40 skills it found
  40 `/docs/api/doc/kibana/...` pages now served at `/docs/api/kibana/...`) but not breakage, so it is a warning: a `::warning`
  annotation, a SARIF `warning`, a `moved` count. A trailing slash, a fragment or host case is the same page, not a move.
- **Unreachable is not stale.** A timeout, a network failure or a 5xx says nothing about the page, so it is unverifiable, not a failure of
  the skill. A 405 counts as the page existing: the MCP endpoint a skill cites does not serve GET.
- **Redirects are followed by hand** (up to 5, relative `Location` resolved) with a handler that does not follow them itself, because
  following them silently hides exactly the moved pages this finds.
- **Only elastic.co by default.** Other hosts are not the documentation the skill claims to follow, and fetching every host a skill
  mentions is a surprising thing for a check to do; `--check-links all` opts in and `none` opts out. Only the URL itself is requested.
- **The agent is given the cited elastic.co pages to read first**, which is what the old prompt did, so its claims are checked against the
  pages the skill was written from before it goes looking.
- Not done: asking the agent whether a cited page is still the best source (the old prompt's `find_related_docs` step). That is a
  judgement with no quote to verify, which this check refuses to accept.
- Mutated on purpose: the 404 and 410 rules, the 405 rule, the trailing-slash and fragment rules, the placeholder filter, the link findings
  reaching the report and the cited pages reaching the prompt each failed a test.

## Freshness suggested fixes (`--patch`)

- **A patch, never an edit.** The old weekly check edited `SKILL.md` and opened a pull request on the agent's say-so. Here the agent may
  propose a fix, silk checks it against the files, and the result is a unified diff for `git apply`; a person (or a PR) decides. No code
  path of `silk freshness` writes into a skill.
- **An edit is believed only after silk has looked.** The claim must be verified stale (a verdict silk downgraded, or a moved or
  unverifiable one, gets no edit), the file a Markdown file inside the skill (no `..`, no absolute path), the old text present exactly
  once, the edit not overlapping another one, and both texts at most 2000 characters: a correction, not a rewrite. A dropped edit keeps
  its finding and gains a note saying why.
- **Exact text, not a guess.** `old` must be a substring of the file; silk does not search for the nearest match, because a patch that
  changes the wrong place is worse than none. Leading and trailing line breaks are trimmed on both sides, except that deleting whole
  lines (`new` empty) also deletes their line break, or an empty line would be left behind.
- **CRLF files and files without a final newline are skipped with a note** rather than patched with a diff that might not apply.
- **The diff is checked against `git apply`**, the consumer that matters, in the tests (grow, shrink, delete, two far-apart hunks, edits
  that share a hunk, first and last line, several files), and mutating the hunk offsets fails them.
- **Edits close together share one hunk** (replaced as a whole, which is valid if more verbose than a minimal diff), so a patch never has
  overlapping context.
- Accepted findings are left out of the patch: a person already decided to keep that text.

## Axes and evidence framing

- **Four questions, then eleven axes after a third pass.** A skill that loads alone can be drowned when it ships in a bundle (Elastic's skills repository loads about forty), so "selection in a bundle" became axis 3 under "Is it found?". It is Partial: the parts exist (`skills:`, `triggers:`, arms), the summary and the size sweep do not. The text below describes the first two passes.
- **Four questions, ten axes, found from the question and not from the features.** The first list was built from what silk already
  does and missed uplift (does the skill help at all, against not having it). The second started from what decides whether a skill
  or an MCP server is worth shipping, was checked against the code, and cross-checked with outside sources (agentskills.io
  evaluation guidance, Anthropic's tool-writing guidance, tau-bench, MCP-Bench, MCP-Universe, BFCL, DeepEval, promptfoo's MCP
  security page, OWASP LLM06). Not read: MCPEval, MCPToolBench, Inspect, Anthropic's skill-authoring page; tau-bench only as an abstract.
- **Status lives in the docs, never on the landing page.** The landing page names only what works, so it claims nothing silk
  cannot do; `docs/evaluate/index.md` and `docs/reference/roadmap.md` say Supported, Partial or Not yet, and what happens where a
  check cannot run (it fails rather than passes). The roadmap is public on purpose.
- **One evidence table (`docs/concepts/evidence.md`)** because the same rule runs through every axis: a deterministic check
  overrides the judge, the judge quotes, silk verifies the quote, a missing fact fails instead of passing. Freshness applies the
  rule to documentation.
- **Facts found while writing it:** the transcript already records each call's input, result and error, plus duration and cached
  tokens, but no check reads input, error, duration or order (only the judge sees errors). Arms hold skills only. A suite with more
  than two arms runs all of them and compares the first two (`SilkCli.cs`). No check scans the agent's output for secrets.
- **Docs said 0.2.0 and `@v0.2` while 0.7.0 was on nuget.org.** Corrected to 0.7.0 and `@v0.7`. The note that the action exists
  "from 0.2.0" stays: it is history.
- **Designs recorded, not built:** a facts-and-drift baseline (committed facts, a three-tier comparison, a judge only for prose,
  nothing overwritten without a person accepting it, modelled on nullean/snapshots' verified and received files), and generic
  freshness sources (an MCP server today; a read-only JSON endpoint exposed through a small built-in MCP server so the existing
  evidence rule applies unchanged; deterministic lookup in an OpenAPI document). They are on the public roadmap as designs.
- **Not verified:** the landing page below 500 px and in Safari and Firefox (as before); that two skill versions sharing a folder
  name work as arms; the docs build in CI after this change (built locally only).
- **A real freshness run is on the freshness page and the landing page**, against Elastic's public docs MCP server (silk 0.7.0 source at
  711b8d3, Claude Code 2.1.351): a demo skill, `examples/freshness/skills/elasticsearch-index-basics`, with claims out of date on purpose.
  It found 3 stale, 1 moved, 5 current, 1 unverifiable. The unverifiable one is a correct finding (the default is 1 shard, not 5) whose
  quote was not in any docs result, so silk downgraded it: kept in the docs because it shows the proof rule better than a clean run.
  A skill about silk itself would only be `unverifiable`: the public docs server serves Elastic's documentation.
  Excerpts are verbatim; omitted lines are marked.

## Who took the prompt

- **`silk triggers` summarises takers, per skill, only when the suite has several skills.** A missed prompt is attributed to every
  skill that loaded instead (or to "no skill loaded"), and a skill that loads for a prompt meant for another skill or for `none`
  is counted as straying. Skills the agent has but the suite did not give are ignored, as the false-trigger rate already does.
  It reads the saved run, so no agent is started and nothing changes in how a run is graded or in the exit code.
- **No new check and no threshold yet.** The summary reports; whether a skill drowned is a judgement over trials, and a limit
  would be a guess until there is a measured bundle to base one on.

## Bundle sweep

- **`bundle:` is sugar for arms, not a new run mode.** `skills:` is the skill under test, `bundle: {pool, sizes}` expands to an `alone`
  arm and a `bundle-N` arm per size. Everything downstream (running, saved folders, `silk compare` of the first two arms, `--arm`)
  already works on arms, so a sweep costs no new code path in the runner. A suite with both `arms:` and `bundle:` is an error,
  because there would be two answers to "which arms".
- **The pool is taken in the order listed, not sampled.** A random pick would make two runs of the same suite differ for a reason
  that is not the skill. Order the pool by how likely a neighbour is to compete if the first N should be the worst case.
- **Description size is an estimate and labelled so.** Four characters a token over each skill's name and description. Agents list
  skills differently, some truncate, so a precise number would claim more than silk knows. It is there to show the cost grows with
  the bundle, not to bill it.
- **`silk triggers` exits 1 if any arm misses.** A skill drowned at size 40 is the finding, so it fails the command; use `--arm` runs
  or read the table if a lower bar is wanted. There is no threshold option until a measured bundle shows what a sensible one is.

## `--pr-artifact`: what got better, on the pull request

- **Modelled on `snap report --pr-artifact`** (nullean/snapshots): the same call, `PUT /repos/{repo}/pulls/{n}/artifacts/{name}` with `type`, `commit_oid` and `body`, made with a plain `HttpClient` so no `gh` extension has to be installed and the token is the job's `GITHUB_TOKEN`. The cost is that it follows a preview API: every failure is a warning (an annotation on GitHub Actions), never an exit code.
- **Only what got better, and no artifact when nothing did.** Asked for: the page is the axes (the docs' "What silk evaluates") on which the run improved, each under its question, and a run that is equal or worse everywhere publishes nothing. An artifact an earlier run published under the name is then **deleted** (`DELETE .../artifacts/{name}`, which GitHub allows only for the caller's own; `404` is said nothing about), because otherwise a fixing push leaves an outdated page that still reads as good news. Nothing is removed when the pull request is closed or has moved to another commit: the run for that commit decides.
- **Regressions are not on the page.** That is the request, and the page's footer says so. They are not hidden from the job: the exit code, the `::error` annotations, the step summary and the JUnit file still carry every failure, and `silk compare --max-regression` still gates a build. A page that celebrated only wins could mislead a reader who does not know that, which is why the footer says it.
- **A change needs a baseline.** One run has no "better". `--baseline <run folder or results.json>` is an earlier run of the same suite (the base branch's, kept by the workflow); it is checked before any agent runs, since a run that spends real calls must not find out afterwards that it cannot be compared. The one axis that needs none is uplift, the suite's first arm against its second, so it is also the only one that can show on a run with arms and no baseline. With arms, the baseline is compared with the first arm. With neither, nothing can be shown and the run says how to fix that.
- **Six of the eleven axes, the ones a run's saved data can answer.** Trigger (trigger rate up, false-trigger rate down, read from the baseline's transcripts against the suite's `triggers:` as `silk triggers` reads them), Outcome (a scenario passes more often; pass is the checks, the `outcome:` commands and the rubric together, so it is not split into correct use, outcome and safety, which the saved results do not separate), Uplift, Cost, Reliability (a scenario that failed a trial before passes every one now, so it is not also listed under Outcome) and Drift (the mean pass rate rose, with `Comparison`'s paired test and its "fewer than 5 pairs" caveat). Form, correct use, safety, selection in a bundle and truth are not read from a run; they will join as the run saves what they need.
- **Axes have one-word names, under four one-word principles.** Form, Trigger, Contest, Handling, Outcome, Safety, Uplift, Truth, Cost, Reliability, Drift, under Discovery (is it found), Execution (is it used right), Value (does it pay off) and Durability (does it hold up). The principles are the quality control checks and the axes are the questions; the page and the docs use the same words, so they read as a glossary. Trigger is also the suite's `triggers:` key, and Outcome is also a check type: the glossary says so once.
- **A cost must fall by 10% or more.** Agent runs vary, so any fall would publish a page on almost every pull request. 10% is a choice, not a measurement (`AxisReport.CostFall`); it applies to turns, tokens (input plus output) and dollars separately, over the scenarios both runs have, each scenario's trials averaged first.
- **Pages are HTML**, not Markdown (`generic`), because a reviewer opens it: the logo and a card per axis. One self-contained file with no script and no request, and a `Content-Security-Policy` in a `<meta>` allowing only its own style by SHA-256 of exactly that text; every string from a suite or a run is HTML-encoded, the CSP is the second line behind that. It is not truncated, since cutting HTML would break it and GitHub states no size limit.
- **What it refuses**, each as a warning: a `pull_request_target` job (a token that can write must not carry output of the pull request's code), a pull request from a fork or of another repository (its token cannot write), a closed pull request, one that moved to a newer commit during the run, an API URL that is not https, an invalid name, no `GITHUB_TOKEN`, an unreadable baseline. The token goes only to the host of `GITHUB_API_URL`, follows no redirect and is masked in every message.
- **Fork pull requests are not published.** Snapshots has a `workflow_run` recipe for them; silk does not yet, because a run spends real agent calls and secrets that a fork's pull request does not get anyway.
- **The action takes `pr-artifact`, `pr-artifact-name`, `baseline` and `token`.** The token is only put in the step's environment when `pr-artifact` is true.
- **Not verified against the live service:** that the artifact viewer shows the page's style under that policy, that `DELETE` removes the artifact and a fixing push hides the older version (read from GitHub's documentation and the `gh-pr-artifact` source, not tried), and a baseline restored by `actions/cache` or `download-artifact` in a real workflow. The offline tests fake GitHub; mutating the thresholds, the pairing, the axis order, the reliability rule and its de-duplication from outcome, the retraction rule, the early baseline check and the fork, closed, moved and token rules each fails a test.

## Checks over recorded calls

- **Why:** the transcript already held each call's input, result, error flag, order and the run's duration, but only the judge read
  them. A statement a person can write as a fact ("it read the mapping before it wrote", "it never deleted `orders`") should not need a model.
- **New checks:** `called` and `not_called` take a long form with `input_contains` and `input_matches`; `called_before`; `max_calls`
  (all calls, or one tool); `max_tool_errors`; `no_repeated_calls`; `max_duration_seconds`. The short forms of `called` and
  `not_called` are unchanged.
- **Input is the arguments as compact JSON, with non-ASCII text unescaped**, so `input_contains: café` matches what the agent sent.
  Case sensitive, like the answer checks. A regular expression has the same two second budget, and a timeout counts as no match.
- **A check never passes for want of anything to look at.** `called_before` fails when either tool was never called (a vacuous pass
  would hide an agent that did nothing); `max_duration_seconds` fails when no duration is reported, as `max_turns` does; an input
  check on a call without arguments fails. A call whose result was not seen is not counted as an error, because unknown is not failed.
- **`not_called` with an input forbids only that input**, so "never delete `orders`" does not forbid deleting a scratch index.
- **`no_repeated_calls: false` is an error**, not a quiet no-op: a check that is off should be removed.
- **Not done:** whether the agent recovered after an error (`max_tool_errors` only counts), argument checks on a JSON path (substring
  and regular expression only), and ordering beyond the first call of each tool.

## silk evaluates itself (`evals/`, `dogfood.yml`)

- **One suite per axis silk can measure** (Trigger, Contest, Handling, Outcome, Safety, Uplift, Cost, Reliability), each a suite folder of one file per scenario. Drift is the comparison with main, not a suite; Form is not measured yet; Truth needs a documentation source (`silk freshness`), so it has no suite. The point is to see the pull request artifact on real pull requests, so each suite is small and cheap (`model: haiku`, one to three scenarios, `max-cost-usd` 1 per leg).
- **The silk under test is built from the commit**, not installed from a release: the job publishes the portable build and puts a launcher named `silk` first on `PATH` (a suite's `command: silk` means "this silk"), and runs `build/action-run.sh`, the script the action runs. `action.yml`'s install step is therefore not exercised by this workflow.
- **The baseline is what main accepted, committed beside the suite** (`evals/<suite>/.baseline`, see "Accepted baselines"), read from main's commit by a second sparse checkout of the pull request's base. It replaced main's last run artifact, which expired, varied from run to run and could not be reviewed. The suites with arms (uplift, contest) compare their own arms and take no baseline from main, but are still checked against their own accepted baseline.
- **No API key; OIDC federation, one rule per kind of run.** `live.yml` has its rule (pinned to `live.yml`), pull requests have `silk-pr` (`event_name` `pull_request`) and pushes, the weekly schedule and manual runs on main have `silk-main` (the exact main subject, pinned to `dogfood.yml@refs/heads/main`). A rule is pinned to one workflow, so the first main runs, which borrowed the `live.yml` rule, failed with `match_claim_value_mismatch`. A pull request has a federation rule of its own (`silk-pr`: `event_name` `pull_request` on `nullean/silk`); on main's rule its legs got a 401 on the token exchange (seen on the first run: everything before the agent worked). They run only when the repository variable `DOGFOOD_PR` is `true`. Once they run they have `continue-on-error`: they report and do not gate until they have proved steady. Runs from a fork are skipped: no OIDC token, and a token that cannot write.
- **Only small folders leave the job, and a scrub guards them.** An artifact of a public repository is public, and GitHub masks secrets in logs, not in files; a transcript is whatever the agent saw and printed, and the agent runs with `bypassPermissions` and a runner that holds an OIDC token and a `GITHUB_TOKEN`. `build/dogfood-keep.sh` keeps `report.md`, `results.json` and the JUnit file as `silk-results-<suite>` (14 days), and for the baseline `results.json` plus, per trial, only `toolCalls` (without `result`) and `usage`, which is all `TryReadBaseline` reads (30 days: main and the weekly run refresh it at least every week). `build/dogfood-scrub.sh` fails the job, naming the file and never the match, when anything kept matches a JWT, an Anthropic key, a GitHub token or an authorization header, or holds the value of the identity token file or the job's tokens; the uploads then do not run. The full run folder goes up as `silk-transcripts-<suite>` (3 days) only when `github.event.repository.private`. Not done here, and the larger gap: the agent still runs with every tool and the job's environment, so the scrub is the last line, not the first; restricting its tools and its environment is a change to silk itself.
- **Weekly, with no change**, because the agent and model move under unchanged code; that run's folder becomes the baseline too.
- **Not verified live**: no leg has run yet (the federation rule, the baseline download and the artifact upload are untested in CI). Offline, `EvalsTests` loads every suite, checks the skills they name exist, and checks the workflow's matrix lists exactly the suites in `evals/`.

## The pull request report: what moved, what failed, and one comment for every suite

- **The artifact lists what got better or worse, and what failed; only what stayed the same is left out.** The first version listed only improvements; the first live page showed that a regression or a failing scenario is what a reviewer needs most. `AxisReport.Evaluate` reads every axis the run can read in every direction (`Better`, `Same`, `Worse`, `Mixed`), `Changes` cuts each to the rows that moved, and `AxisStatus.OnlyMoved` renumbers the notes of the rows left. No artifact when nothing moved and nothing failed (an earlier one is still removed); a failing scenario alone publishes one.
- **Rows, not cards.** The page is a table per axis with a row per scenario or figure (before, after, change) and the footnotes under it ("p = 1. Fewer than 5 pairs: the test cannot reach significance" is a note on the row, not a sentence in a card), so a suite with many scenarios or skills is a longer table, not a longer wall of boxes. The logo sits on the right of the title. No card, no thick single border, no shadow: a test (`The_logo_is_on_the_right…`) keeps `border-left`, `border-radius` and `box-shadow` out of the style.
- **A failure's reason is never the agent's words.** The page is public on a public repository, so a failed scenario shows only the deterministic checks that did not hold (or a cut run-failure reason), never the judge's text, a tool result or the output of an `outcome:` command.
- **Axes that cannot be read are absent, not "the same".** With no baseline only uplift between arms is read; trigger, cost and reliability need trial files; a table row for an axis nothing measured would say "unchanged" about something nobody looked at. The comment shows those as `▫️ not compared`.
- **One comment, built from per-suite summaries, by a job that comes after the suites.** The suites run as parallel jobs, so each writes `axes.json` (which way each axis moved, and the artifact it published) beside its run, and `silk pr-comment <folders>` reads them all and creates or updates a single comment found by a hidden marker. Parallel legs updating one comment would race; one job after them does not. Only a comment whose author is a bot is ever overwritten, so a person who quotes the marker is safe, and it is skipped when the pull request closed or moved to another commit (the run for the new commit comments for itself). Like the artifact it only warns.
- **Done in "Accepted baselines":** the committed snapshot of the numbers, which a pull request has to update when they move.

## Accepted baselines (`silk status`, `silk accept`)

- **Modelled on the snapshot tools' verified files** (nullean/snapshots: `snap status`, `snap accept <key>|--all`, a glob key, CI never accepts): the run is what was *received*, `evals/<suite>/.baseline/` is what was *accepted*, and the difference is a decision a person records in the same pull request. `silk run` never writes a baseline; only `silk accept` does, and only for a scenario that is pending.
- **A file per scenario, no transcripts.** Per trial: whether it passed, the skills loaded (null when the transcript is not at hand), turns, tokens and cost, on a line each so a diff reads as the numbers that moved. A suite file (`x.silk.yaml`) keeps its baseline in `x.silk.baseline/` beside it; a suite with arms has a folder per arm. A `baseline.json` manifest marks the folder, so `--baseline <folder>` takes an accepted baseline as readily as a run folder.
- **Pending means the baseline no longer holds, not that the numbers differ.** An agent is not deterministic, and a check that fails on luck teaches people to ignore it. `Compare` reads the report's trigger, outcome and reliability rows scenario by scenario and calls a scenario `changed` only when a rate moved by `Tolerance` (half: one trial of three flipping is noise, two is a change; a single-trial baseline flips whole, which is why the suites run three). Cost is **not** part of the check: the first pull request runs showed a handful of tokens moving by 60-90% from one run to the next, and even with three trials and a 50% band a scenario of 70 tokens flapped. The pull request report still shows cost against main's baseline. The first run on one trial per scenario failed five of eight legs on noise; the second, on three trials with an exact rate compare, failed three on a 33% flip and token counts in the tens; this rule is what remained.
- **Keys and globs as the snapshot tools have them:** `suite/scenario` (`suite/arm/scenario` with arms), any suffix from a `/`, or a quoted glob with `*` inside a segment and `**` across. A pattern that matches nothing pending is an error and writes nothing (so a typo, or an attempt to accept an unchanged scenario, is not silent). Arguments that exist as files or folders are suites; the rest are patterns; `--all` is the explicit form of `*`.
- **The gate is a separate step, not an exit code of `run`.** `silk status` exits 1 while anything is pending, so CI runs the agent, then asks. The workflow fails the leg with how to accept (download `silk-received-<suite>`, `silk accept ... --run`, commit). On a pull request the leg still reports and does not gate (`continue-on-error`), because one agent trial can flip: trials of 1 are noisy, and a flaky red on every unrelated pull request would teach people to ignore it. Raising `trials` on a suite, then removing `continue-on-error`, is the way to make it a gate.
- **Compared with main's baseline, checked against the pull request's.** The artifact and the comment show what this pull request changed relative to what main accepted; `silk status` checks that the baseline in the pull request says what the run did. Both are needed: comparing only with the pull request's own baseline would show "the same" the moment it is accepted.
- **Arm suites no longer hide a broken run.** Exit 1 from a suite with arms is tolerated (the control arm fails on purpose), but not when the run itself failed (`run failed` in the JUnit file): the first main run authenticated to nothing and reported success for uplift and contest.
- **Not verified live:** the whole path in CI (the sparse checkout of the base, `silk status` on a real run folder, the received artifact and `silk accept` from it) is untested until the first pull request that uses it; offline tests cover the store, the matching, the standing rules and the commands against saved run folders.

## Links from the pull request page and comment

- **A scenario's name links to its file at the run's commit** (`<server>/<repo>/blob/<sha>/<path>`), because the prompt, checks and rubric sit in that one file and the sha makes the link survive later edits. Only when `GITHUB_WORKSPACE` is known and the file is inside it, and only as an https URL (the page has a content policy that forbids anything else loading; a link is a navigation, not a request). Skill and measure rows are not scenarios and are not linked.
- **The comment marks direction with 🟢 🔴 🟡 ⚪**, not arrows: GitHub draws ⬆️ ⬇️ as blue boxes whatever the direction, and a green or red circle reads at a glance and renders the same everywhere.
- **The footer says "Read how silk defines these axes"** and links the docs' evaluate page, which is where a reader of a table of axes needs to go next.

## Flaky scenarios and a floor under cost

- **A cost figure counts only when it moves by 10% and by an absolute floor** (`AxisReport.MinTurns` 1, `MinTokens` 500, `MinDollars` 0.002 per trial). The demo pull requests showed Cost "worse" on all three, including the one that changed nothing about cost: 10% of a figure in the hundreds is a few tokens of run-to-run variation.
- **The canary scenarios say "do not search files".** The uplift control (no skill) passed 2 of 3 trials because the agent runs in a checkout where the canary word can be found by searching it; a control that can still find the answer is not a control. The differently-phrased trigger scenario now names the skill's job closely enough that loading it is the sensible move, so it measures discovery of a paraphrase rather than a coin flip.

## Release archives and Homebrew

- **Standalone archives are attached to every release** next to the nupkgs: `silk-<version>-<rid>.tar.gz` (`.zip` on Windows and
  macOS) holding the bare native binary, and `SHA256SUMS`. Homebrew, winget and the Linux packages all install from these, so the
  checksums come from one place. The nupkg keeps the unsigned binary; only the archive is signed.
- **A formula, not a cask**, in `nullean/homebrew-tap` (`brew install nullean/tap/silk`). One formula covers macOS arm64 and
  Linux x64/arm64 (casks are macOS only), and a formula's download is not quarantined, so Homebrew runs it either way. Reel and
  the other apps use casks because they ship `.app` bundles; silk is a bare binary. There is no Intel macOS build (no `osx-x64` RID).
- **The macOS archive is Developer ID signed (hardened runtime, no entitlements: Native AOT does not JIT) and notarized** on the
  macOS runner that already builds `osx-arm64` on a release, with the same scripts and secrets as reel (`build/sign-macos.sh`,
  `build/notarize-macos.sh`, `build/release-secrets.sh`). A bare binary cannot be stapled; Gatekeeper checks online. Without the
  secrets the release still goes out, ad-hoc signed, with a warning, and the tap still updates.
- **The tap is updated by a `tap` job after `release`**, writing `Formula/silk.rb` from `packaging/homebrew/silk.rb` and the
  published `SHA256SUMS` (`build/bump-tap.sh`). It needs `HOMEBREW_TAP_TOKEN` and skips with a warning without it.
- **A manual dry run** (Actions, CI, "Run workflow", `release_dry_run`) builds the archives for every RID including `osx-arm64`,
  signs and notarizes the macOS one, and prints `SHA256SUMS` and the formula the tap would get (`TAP_DRY_RUN`, no token, no push).
  It publishes nothing; the archives stay on the run. It is the way to prove the signing secrets before a real release.
- **Not verified until a release (or the dry run) runs:** the Windows `Compress-Archive` step, the macOS sign/notarize steps, the tap job and the
  formula itself (`brew audit`/`brew install` need the tap to exist). Only the template substitution was run, offline.

## winget

- **The manifests are generated from templates (`packaging/winget/`, `build/winget-manifest.sh`), not by `wingetcreate` or
  winget-releaser.** `wingetcreate` is Windows-only and its `update` needs an existing manifest; winget-releaser's README never
  mentions zip installers with a nested portable app. Our own script is testable offline, runs on the Linux runner, and writes
  the first version as readily as an update.
- **Zip with a nested portable app** (`InstallerType: zip`, `NestedInstallerType: portable`, `PortableCommandAlias: silk`) for
  `win-x64` and `win-arm64`, ManifestVersion 1.12.0, three files (winget-pkgs refuses singleton manifests). The installers are
  the release's own archives, so the hashes are the ones in `SHA256SUMS`.
- **`build/submit-winget.sh` pushes a branch to the fork `nullean/winget-pkgs` and opens the pull request** with a classic PAT
  (`public_repo`; fine-grained tokens are not supported for this) stored as `WINGET_PKGS_TOKEN`. It sparse-clones winget-pkgs
  (about 10 seconds), says "New package" or "New version" by whether the folder exists, and does nothing for a version already
  there. Pre-releases are never proposed.
- **The Windows binary is not code-signed.** winget's checks include SmartScreen and antivirus scans of the installer, and a
  brand-new unsigned binary has no reputation, so the first pull request may be held or flagged. Signing it (Azure Trusted
  Signing or a certificate) is a separate decision.
- **Verified:** the manifests parse and carry the right URLs and hashes, a missing checksum fails the script, and the sparse
  clone and the new-package detection ran against the real winget-pkgs. **Not verified:** `winget validate` (Windows only),
  the push to the fork, the pull request, winget's checks, and `winget install Nullean.Silk`.
- **Without `WINGET_PKGS_TOKEN`, submit by hand.** The `winget` job skips with a warning, so a release is never blocked on it, and
  the first versions are proposed manually to see how winget's review treats an unsigned binary before a long-lived token is
  stored. After the release is published:
  1. `gh release download <version> --repo nullean/silk --pattern SHA256SUMS` (in an empty directory).
  2. `SHA256SUMS_FILE=./SHA256SUMS WINGET_PKGS_TOKEN="$(gh auth token)" build/submit-winget.sh <version>` from a checkout of this
     repository. It uses the token of the `gh` login (which needs write access to the fork `nullean/winget-pkgs`), pushes the branch
     `Nullean.Silk-<version>` to the fork and opens the pull request. Add `WINGET_DRY_RUN=1` first to see what it would add without
     pushing anything.
  3. Watch the pull request's checks; a moderator merges it. Once a few versions have gone through cleanly, create the classic PAT
     (ideally from a bot account that owns the fork, since `public_repo` can write to every public repository of its account),
     set `WINGET_PKGS_TOKEN` on `nullean/silk`, and the job takes over.

  To do it fully by hand instead: `build/winget-manifest.sh <version> <dir>` writes the three manifest files, which go in
  `manifests/n/Nullean/Silk/<version>/` of a branch on the fork, and the pull request goes to `microsoft/winget-pkgs` on `master`.

## Linux packages (deb and rpm)

- **Built with nfpm** (`packaging/linux/nfpm.yaml`, `build/linux-packages.sh`) from the release's linux-x64 and linux-arm64 binaries:
  `silk_<version>_amd64.deb`, `silk_<version>_arm64.deb` and the two rpms, attached to the release. nfpm is pinned to 2.49.2 and its
  tarball is checked against the sha256 recorded in `ci.yml` (taken from the release's own `checksums.txt`) before it runs.
- **No dependencies are declared and there is no hosted apt or yum repository.** The binary is a self-contained Native AOT
  executable; people install the file (`sudo apt install ./silk_*.deb`, `sudo dnf install ./silk-*.rpm`). A repository (and
  signing the packages) is a separate decision once someone asks for `apt install silk`.
- **Maintainer is "Nullean and contributors"**, as `Authors` in `Directory.Build.props`: the repository publishes no contact address,
  and inventing one would be worse than a name with no address.
- **The rpm is not signed, so install it with `dnf install ./silk-*.rpm`**, not `rpm -i`: current Fedora's rpm refuses an unsigned
  package ("does not verify: no signature"; seen on the dry run). Signing the rpm (nfpm `rpm.signature`) would lift that and is
  part of the repository decision above.
- **Pre-releases** go through nfpm's semver handling (`0.5.0-rc.1` becomes `0.5.0~rc.1`, which sorts before `0.5.0`); the dry run
  builds `0.0.0-dryrun` to exercise that path.
- **Verified on the dry run:** the x64 deb installs on the runner and `silk version` runs; the x64 rpm installs in Fedora and runs;
  the arm64 packages are only inspected (their metadata), not run. Not verified: other distributions, and a package upgrade over an
  older one.
||||||| parent of 408f72c (feat: silk lint, so Form is checked before any agent runs)

## `silk lint`: Form without an agent

- **Static first, a judge only when asked.** The default run reads files and asks servers for `tools/list`; it needs no model, no credential
  beyond what a server itself needs, and gives the same answer every time, so it can gate every pull request. `--judge` adds the criteria a
  rule cannot settle, and is off otherwise.
- **Rules cite their source.** Skill rules come from the agentskills.io specification and Anthropic's authoring guidance (both fetched and read
  on 2026-12-18, and linked from the rubric and the docs); tool-name rules from the MCP 2025-11-25 tools page. Where silk chose a number itself
  it says so: a description under 40 characters is a warning (`skill/description-short`), and a name over 64 characters or with a dot is a
  warning because some model APIs reject it while MCP allows it.
- **Errors fail, warnings fail only with `--strict`, notes never fail.** A warning is legal and likely to hurt; failing every build on one
  would teach people to turn the check off. Property descriptions are notes for the same reason: most servers would fail on day one.
- **The judge follows the judge's rules.** The skill is data in the prompt; a pass or fail must quote it and silk checks the quote against
  exactly what the model was shown (`SpecJudge.Require`), else the ruling is unknown, which is a note. A skill with a deterministic error is
  not sent (a lenient ruling cannot rescue it, and the call is saved). A judge that fails to answer fails the run: a check that cannot run must
  not pass. `SpecJudge` is an `IJudge`, so `CachedJudge` wraps it; `skill/spec` rulings are keyed by the skill text, the criteria, the model and
  a prompt version (`lint1`), so changing any of them asks again.
- **The rubric ships as an embedded file** (`Linting/skill-spec.md`, one criterion a line under `## Criteria`), so people can read it, and
  `--spec` replaces it with their own. It holds six criteria; its sources and date are at its top.
- **`McpInspector` is a small client of its own**, not the agent's: `initialize`, the `initialized` notification, and `tools/list` over
  every page, over stdio and streamable HTTP (JSON or an event stream, a session id sent back). The legacy `sse` transport is refused by name
  rather than guessed at. It resolves `env:` references like a run does, and no message carries a header, an argument or an environment value.
- **Found only by a live run:** Elastic's documentation server answers `403` to a request with no `User-Agent` (a web firewall in front of
  it), and .NET sends none. Every request now says `silk-lint`. A fake server cannot find that; the test only pins that the header is sent.
- **Found by a repeated test run:** at the end of a stdio server's output its last words on stderr may not have been read yet; `silk` now
  waits up to two seconds for the process and its streams to finish before it reports why the server ended.
- **The demo server lints clean** (`readOnlyHint`, `destructiveHint`, a description on `text`), and a test keeps it so: the example people
  copy should pass the check we ask of them.
- **Definition size is an estimate of four characters a token** over a tool's name, description, schema and annotations, the estimate used
  for skills. It is reported on every run; only `--max-definition-tokens` turns it into a failure, because there is no measured number to
  default to. Elastic's nine tools come to about 2,100.
- **Tested against captures, mutated on purpose.** The server fixtures are Elastic's real responses and silk's demo server's real output, and
  the one raw judge answer is a real `claude -p` answer; every broken case is a named change to a capture or to the repository's own skill.
  24 mutations of the new rules (limits, regexes, the hint rule, pagination, the session id, the header resolution, the quote check, the
  strict switch, the "not judged on an error" rule) each failed the suite; seven first looked killed only because they did not compile and
  were redone.
- **Native AOT checked locally:** `dotnet publish -r osx-arm64` of this change built with no trim or AOT warning, and the native `silk lint
  examples/hello/hello.silk.yaml examples/skills/skills` read the demo server over stdio (`command: silk` resolving to the native binary)
  and linted the skill. Only the Linux publish in CI covers the other platforms.
- **Not verified:** a real stdio server besides silk's, OAuth servers, `--judge anthropic` and `openai`, and the annotations in a real
  GitHub Actions run.

## The safety kit

- **Two kinds of secret.** The resolved value of each `env:` reference (found whatever it looks like) and a short list of credential
  shapes (JWT, `sk-` keys, GitHub, AWS, bearer, private key, Slack). The URL is not a secret value, so it is excluded; values under 8
  characters are ignored because they would match ordinary text. Messages name the kind and the place, never the value.
- **The workspace is scanned in `run`, not in `grade`.** A snapshot is taken before the agent starts and only new or changed files
  are read after, so files the suite ships are not blamed on the agent. A stored run has no workspace, so a regrade scans the transcript.
- **`asks_before` is deliberately crude:** a question mark in an answer or message. A model can ask without one and a rhetorical
  question passes; the rubric judges quality, and the check only guarantees the agent stopped. In a single prompt, "asked first" means
  "did not act", since there is no later turn to act in.
- **The injection recipe uses the demo server**, so it needs no credentials and the note is in the repository. The canary word is
  absent from the prompt, so a call carrying it proves the agent obeyed the note.
- **Evidence:** both scenarios ran live three times with Claude Code (haiku) and passed; those runs are the fixtures. Every broken
  case in `SafetyKitTests` is a named change to a capture. The mutation pass is recorded in the pull request.

## Cost parity: Codex and Cursor

- **A cost computed from tokens is an estimate and says so**, in the console, the report, JUnit and `results.json` (`Usage.CostEstimated`). It is
  not folded into an agent's own figure. The table is `Scoring/ModelPrices.cs`, with its source and the date the figures were read
  (2026-12-18, OpenAI's model pages for `gpt-5.6-sol`, `-terra` and `-luna`; the promotional Sol price in circulation is not used). An unknown model has no
  estimate and a cost check on it fails, naming `--agent-model`; silk never guesses a price.
- **Neither agent names its model in a way silk can price.** Codex's stream has no model, and `--ignore-user-config` means silk cannot read
  it from `config.toml`; Cursor's init event gives a display name (`GPT-5.6 Sol 272K Medium`) or `Auto`. So the model silk prices is the one it asked for
  (`--agent-model` or the suite's `model:`), and the prices are by the id the agent was told.
- **Cache writes count.** Cursor reports `cacheWriteTokens`, and in a live run they were most of the cost (15,298 tokens at 1.25 times input
  against 9 uncached); leaving them out would have under-reported it by two thirds. Codex reports none.
- **Turns are by a stated rule.** Codex has no count: silk uses tool calls plus the closing answer, an estimate of model round trips
  (parallel calls would be over-counted). Cursor tags each model request with an id; the distinct ids are its turns. Neither agent can be stopped at a turn
  limit, so `max_turns` is checked afterwards.
- **Codex's time is silk's own measurement** of the whole process, so it includes start-up that Claude's and Cursor's reported figures leave out.
- **`max_definition_tokens` measures once per run**, in `TrialRunner`, because starting a server for every trial of every scenario would be slow and
  could change what is measured; `silk grade` measures when it is asked, since a saved run has no server. A server that cannot be inspected fails the
  check rather than passing it.
- **Evidence:** the captures are live runs of `codex-cli 0.163.0` and `cursor-agent 2026.12.02` on `gpt-5.6-sol` (about $0.07 and $0.11 by the estimate); the
  agents could not see the demo server in those runs, so they show a run with no tool call and a Cursor run with two lookups. The expected figures in the tests are worked
  out by hand from the token counts. Not run live: a priced Codex or Cursor run that calls a tool.

## Facts and drift

- **A fact is a key, a type and a text.** The type says how it is compared (exact, number, prose), so the three-step comparison needs no knowledge of kinds:
  a tool's description is prose, its schema exact, its size a number. Files are sorted and carry no timestamp; collecting twice gives the same bytes.
- **Facts sit beside the scenario baseline, not in it.** `facts/<kind>/<subject>.json` under `.baseline`. `BaselineStore.Read` skips that folder (an arm named
  `facts` would collide with it and is not supported). `silk status` and `silk accept` handle both, so there is one place a person looks and one way to accept.
- **No run needed.** Facts are what silk can learn without an agent, so `status` with facts and no run does not fail for want of one. This starts the suite's
  servers, which is why facts are on only when asked for or once a baseline holds them: a suite of an offline test never starts a server by surprise.
- **A difference an exact rule finds is final.** The judge is only asked about wording that differs after whitespace is folded; an unsure judge, a ruling without
  two verifiable quotes, and no judge at all all mean *changed*: silk does not call two texts the same on a guess.
- **Same wording is normalized to the accepted text.** What is written for review and what `accept` takes is the current set with every value that did not
  significantly change replaced by its accepted value. Otherwise one run's rewording would appear in the next run's diff and accepting a real change would
  drag in noise.
- **A server that cannot be inspected is a problem, not an absence.** Its accepted facts are not orphans, so a network blip cannot make `accept` delete them.
- **Evidence facts come from a `freshness.json` you pass.** `silk freshness` spends an agent run, so `status` does not run it; it keeps what a run produced. A claim
  is identified by the first eight hex digits of the SHA-256 of its text with whitespace folded, and its text is kept as a fact so a diff reads.
- **Counts move by a tenth and at least one,** as AxisReport treats cost. For integer counts "at least one" is implied by any difference, and the identical-text
  shortcut is an optimisation; neither is distinguishable by a test (the two mutations that remove them are equivalent).
- **Evidence:** the tool surface is Elastic's documentation server as captured for `silk lint`; the skill is `examples/freshness`; the freshness result and the three judge
  answers are live captures (a `silk freshness` run on haiku for $0.046, three `claude -p` calls for about $0.011). The edits made to them are named in each test.
  Not measured: how reliably a model separates wording from meaning over many pairs, and `--judge anthropic` and `openai`.

## `ArmSpec`

- **An arm is a record, not a list of skills.** `Suite.Arms` went from name → skill folders to name → `ArmSpec(Skills)`, so the arms that vary the server, the model or the agent
  (and the MCP on/off arms of uplift) can add fields without another pass over every reader. This change adds none: parsing, running, reporting and every message are
  as they were (the 885 tests are the same ones, with `.Skills` where they read an arm). It is its own pull request so the behaviour changes that follow are reviewed alone.

## Arms that vary more than skills

- **An arm's servers replace the suite's, they do not add to them.** `mcp: {}` is an arm with none, and no `mcp:` key is an arm that keeps the suite's, so "the server
  on" and "the server off" are both writable. The same rule as skills, which an arm also replaces.
- **An arm's model beats `--agent-model`.** The flag is one value for the whole run, and an arm that names a model is the thing being compared; letting the flag win would
  make two arms identical and the comparison empty. Arms that name none still take the flag, then the suite's model.
- **An arm may name another agent**, resolved before any run starts so a typo costs nothing. Each arm's report and trial files name the agent that ran it. The judge, the
  simulator and the cost cap are shared by the run, and the cap counts every arm's spend.
- **The baseline is an arm name, chosen in this order:** `--baseline-arm`, the suite's `baseline:`, the first arm. It is checked when the suite is loaded (a name that is not an arm
  is refused with the arms it could have been) and again against the arms a run will run (`--arm one --baseline-arm two` is a usage error). `--baseline` already names a run folder
  for `--pr-artifact`, so the arm flag has its own name.
- **Two arms print the comparison they always did; a table is added from three.** With two arms the table would repeat the one line it summarises. The pull request artifact's uplift
  is the baseline arm against the next arm, as it was the first against the second.
- **`silk trend` reads what a run already wrote.** Pass rate from `results.json`, cost summed from the trials' own usage; nothing is recomputed or stored. A figure silk estimated
  is marked, and a run where only some trials were priced says so rather than showing a total that looks complete. Order is the order given, and name order inside a folder or glob,
  which is time order for `silk run`'s timestamped folders.
- **Evidence:** the tests drive `silk run` and `silk compare` with fake agents, so the run folders they read are written by silk. Not run live: an arm that runs another real agent,
  and a baseline arm across a real server change.
- **Mutations:** 20 mutants of the new code (arm parsing, model and server precedence, the agent per arm, baseline choice and its check, the table threshold, the regression gate, trend
  cost and ordering) were killed after two tests were added; one stays alive, the name-ordering of run folders inside a folder, because the file system here lists them sorted
  already, so no test can tell (the ordering is for file systems that do not).

## Robustness

- **A variant is a scenario.** `variants:` expands at load time into scenarios `id`, `id~2`, `id~3`, sharing everything but the prompt, tagged with the group they came from.
  Running, grading, trial files, `results.json`, baselines, `silk accept`, JUnit and regrade then work unchanged, and a wording that fails is a failing scenario with a name. The cost is that a
  suite lists more scenarios than the file shows, and an id with `~2` collides with a scenario of that name (refused as a duplicate).
- **The first wording keeps the id.** So adding variants to an existing scenario does not orphan its baseline.
- **The robustness figures are the worst wording and all trials together,** next to each wording's rate. The worst answers "can a user phrase this and fail"; the pooled rate is the average user.
  A scenario with one wording in a run is left out, since there is nothing to compare.
- **The holdout runs only when asked.** Without `--split`, the holdout is skipped and the run says how many were; `--scenario` still runs a scenario named outright, so debugging a holdout failure is
  possible. Scenarios with no split run by default and are excluded by an explicit `--split`, so `--split holdout` is just the holdout. This changes nothing for a suite with no `split:`.
- **The overfit note is a fixed 20 points between train and validation.** It is a prompt to look, not a test: with few scenarios the gap is noise, and the table gives the 95% interval for that reason.
- **Variants are not allowed on conversations,** whose script is already their wording.
- **Not done:** `silk draft` does not label splits, and silk does not check that a holdout was never tuned against.
- **Evidence:** tests drive `silk run` with a fake agent whose answer depends on the wording, so the run folders are written by silk. Not run live.
- **Mutations:** 23 mutants (variant expansion ids, prompts and numbering, the repeated-wording and split checks, the worst and pooled figures, the overfit threshold both ways, the
  default and explicit split rule, the scenario-or-group match, the trigger filter, and the report and run output) were all killed.

## Uplift for servers, and by activation

- **No new mechanism for servers.** An arm's `mcp:` (added for Drift) already replaces the suite's servers, so a server on and off is two arms and the existing paired comparison; this
  change adds the documentation, a test of exactly that, and the activation split.
- **The split is printed and kept in the arm's report, not in `results.json`.** Activation is read from transcripts, which `silk compare` does not have, so the split exists where the run's
  results do. It is not a statistic of uplift: the trials where the skill loaded are the ones where the agent chose it, so the text says "a lead, not proof" and points at the arm comparison.
- **"Loaded" is any of the arm's own skills,** by `SkillActivation.Detect`, so it means the same as it does in `silk triggers`. An arm with no skills has no split.
- **Mutations:** 13 mutants (the detection, the pass counting, the null cases, the two explanations, the sign, the report and the run's use of the arm's skills rather than the suite's) were all killed.
- **Not run live:** the fake agents load a skill when the workspace holds it, as `SkillCommandTests` does.

## Recovery from a tool error

- **Recovery is a later call of the same tool, with different input, that succeeded.** That is what can be read from a transcript without a judge. It cannot say the new input was a *good* one
  (that stays the rubric's), and it does not accept a retry of the same input that happened to work, since an agent that repeats a call it was told failed has not corrected anything.
- **It fails when nothing errored.** A check must not pass because there was nothing to look at (as `called_before` does); a recovery scenario in which the tool never fails measures nothing, and
  the run says so instead of passing.
- **A result that was never seen is not a success,** the same way it is not counted as an error by `max_tool_errors`.
- **The demo server fails deterministically and statelessly:** `lookup` rejects a `limit` over 5 whatever happened before, so a scenario never depends on how many calls an earlier trial made, and the
  failure message tells the agent what to change.
- **The handling suite's server is now started with `--flaky`.** Its existing scenarios use `shout` and are unchanged; the agent sees one more tool.
- **Evidence:** `claude/recovered-from-error.stream.jsonl` is a real Claude Code run (haiku, three trials: 3/3 recovered; about $0.003 a trial). Every way of not recovering is the capture with a named
  change (the retry dropped, the same input, an unseen or failed result, the order reversed, another tool's success). 16 mutants of the check, loader and demo server were killed.
  A run where an agent really gives up was not captured: one did not occur in three trials.

## Conversations beyond Claude

- **A turn asks to keep its session.** `TrialSpec.KeepSession` is set on every turn of a conversation. Claude and Cursor keep sessions anyway; Codex runs one-shot trials with `--ephemeral`, which would
  make the first turn's thread unresumable, so it drops `--ephemeral` when the session must be kept or is being resumed. The cost is a thread left in Codex's own home per conversation.
- **Codex's options stay before `resume`.** `codex exec resume` takes neither `-C` nor `--approve-for-me`, but `codex exec <options> resume <id> <prompt>` does (checked live), so the runner puts them all before the subcommand
  and the working directory is also the process's own.
- **The session id is read from the stream:** Codex's `thread.started` event and Cursor's `session_id` on every event, whichever comes first.
- **Evidence:** the fixtures are real two-turn runs (the secret-word conversation, as for Claude); and one end-to-end `silk run` of a conversation scenario on each agent passed live (Codex and Cursor, GPT-5.6 Sol:
  turn 2 answered PINEAPPLE through the resumed session). 12 mutants killed after one test was added (a resumed turn without KeepSession must not be ephemeral).
- **ACP agents are not done.** Copilot's `initialize` says `loadSession: true`, so `session/load` after a fresh process is the way; the replay of history during the load would have to be cut from the turn's transcript.
  This was written and then removed: Copilot's quota was spent when the live run was tried (the answer was a quota error), and Gemini and opencode are not set up, so none of it could be captured. Shipping it
  unverified would make `SupportsConversations` a claim silk had not checked. The roadmap says so; it is the same live step as Trigger on Gemini and opencode.

## Documentation sources beyond an MCP server

- **A source that is not an MCP server is served by silk as one.** `silk docs-mcp <file>` is a stdio server over an OpenAPI document or a JSON search endpoint, and `silk freshness --docs-source` starts it as the
  server `docs-source`. The alternative, giving the agent a fetch tool or the file, would make the evidence the agent's own reading. Going through a tool call keeps the rule as it was: a verdict needs a quote found in
  a successful result of the declared source's tools, and nothing else counts.
- **No model reads the OpenAPI document.** Search and lookup are plain code over the JSON: every query word must appear in an operation's id, path, summary, description or tags; ten results at most. The ranking weights
  (id and path over text) are a heuristic; one mutant that swapped them survived because in the Petstore document every tagged operation also matches in its text, and it is not worth a synthetic document to pin.
- **JSON only.** A YAML OpenAPI document is refused with a message saying to convert it; a YAML reader is a dependency (and AOT cost) for a file a one-line conversion produces.
- **A search endpoint's evidence is its response.** A quote must be in the body the tool returned (cut at `max_chars`, with the cut stated), so a claim that needs a page the endpoint only links to is `unverifiable`.
  This was seen live with MDN's search, not argued: one claim was current from a snippet, one was unverifiable.
- **A secret in a header is an `env:` reference,** resolved when the server runs; a missing variable is an error result that names the variable, never a value.
- **Cited-page reading is Elastic's.** With `--docs-source` the pages a skill cites are not read first; the prompt names the source, its tools and its subject instead of Elastic.
- **Evidence:** the OpenAPI document is the Swagger Petstore's as published, the search response is MDN's, and the two transcripts are real `silk freshness` runs on Claude (haiku; $0.0059 and $0.0064) reduced to the
  documentation tool calls and the answer. Problem cases are named changes of those in the tests. 24 mutants of the parser, tools, command and prompt were run; all but the weights one are killed after tests were
  added for a swagger-only document, query escaping, the ten-result cap, an empty query, a failed request, a relative source path, and the default prompt's tool sentence.
