using Nullean.Argh;
using Nullean.Silk.Agents;
using Nullean.Silk.Cli;
using Nullean.Silk.Running;

var app = new ArghApp();
app.Map<SilkCommands>();

return await app.RunAsync(args);

namespace Nullean.Silk.Cli
{
	/// <summary>
	/// silk: evaluate MCP servers and agent skills. Exit codes: 0 ok, 1 a scenario failed, 2 usage or an invalid suite,
	/// 3 an IO error or an agent run that itself failed.
	/// </summary>
	internal sealed class SilkCommands
	{
		/// <summary>Print the version of silk.</summary>
		public static int Version() => Version(Console.Out);

		internal static int Version(TextWriter output)
		{
			var version = typeof(SilkCommands)
				.Assembly
				.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
				.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
				.FirstOrDefault()?.InformationalVersion ?? "unknown";
			output.WriteLine($"{SilkInfo.CommandName} {version}");
			return 0;
		}

		/// <summary>
		/// Comment on the pull request with one table over every axis: which way each moved and in which suites, from the axes.json that silk run
		/// --pr-artifact leaves in each run folder. One comment, updated in place. Only ever warns.
		/// </summary>
		/// <param name="folders">Folders to search for axes.json (the downloaded results of every suite's job).</param>
		public static Task<int> PrComment([Argument] string[] folders) => Cli().PullRequestCommentAsync(folders);

		/// <summary>
		/// Say which scenarios of a run differ from the accepted baseline kept beside each suite (changed, new, orphan), and exit 1 while any are.
		/// Runs no agent. See accept.
		/// </summary>
		/// <param name="suites">Suite folders or *.silk.yaml files; each has its baseline in .baseline beside it.</param>
		/// <param name="run">The run folder to compare (a folder per suite name inside it is used when there is one). Defaults to the newest under .silk/runs.</param>
		/// <param name="facts">Also compare what silk can learn without an agent (each server's tools, each skill's folder) with the accepted facts in .baseline/facts, and write what changed beside them as *.received.json. On by itself once the baseline holds facts; with no run to compare, only the facts are.</param>
		/// <param name="freshness">A freshness.json from silk freshness, kept as evidence (repeat for several).</param>
		/// <param name="judge">Decide with a model whether reworded descriptions still mean the same: cli, anthropic or openai. Without it any change of wording is reported.</param>
		/// <param name="judgeModel">The model for an API judge.</param>
		public static int Status(
			[Argument] string[] suites,
			string? run = null,
			bool facts = false,
			string[]? freshness = null,
			string? judge = null,
			string? judgeModel = null
		) => Cli().Status(suites, run, new SilkCli.FactOptions(facts, freshness ?? [], judge is null ? null : new JudgeChoice(judge, judgeModel, null)));

		/// <summary>
		/// Accept what a run did as the baseline: write the pending scenarios of the suites named to their .baseline folder, to be committed with the
		/// change that moved them. Name scenarios (a key such as handling/shouts-once, a suffix, or a quoted glob such as 'handling/*' or '**'), or pass --all.
		/// </summary>
		/// <param name="arguments">Suite folders or *.silk.yaml files, and the scenarios to accept.</param>
		/// <param name="all">Accept every pending scenario of the suites.</param>
		/// <param name="run">The run folder to accept from. Defaults to the newest under .silk/runs.</param>
		/// <param name="facts">Also accept the pending facts (keys such as facts/surface/docs); on by itself once the baseline holds facts.</param>
		/// <param name="freshness">A freshness.json whose evidence is accepted too (repeat for several).</param>
		/// <param name="judge">Decide with a model whether reworded descriptions still mean the same: cli, anthropic or openai.</param>
		/// <param name="judgeModel">The model for an API judge.</param>
		public static int Accept(
			[Argument] string[] arguments,
			bool all = false,
			string? run = null,
			bool facts = false,
			string[]? freshness = null,
			string? judge = null,
			string? judgeModel = null
		) =>
			Cli().Accept(arguments, all, run, new SilkCli.FactOptions(facts, freshness ?? [], judge is null ? null : new JudgeChoice(judge, judgeModel, null)));

		/// <summary>List the scenarios in a suite.</summary>
		/// <param name="suite">The suite file (*.silk.yaml), or a suite folder (suite.yaml plus one file per scenario).</param>
		public static int List([Argument] string suite) => Cli().List(suite);

		/// <summary>
		/// Run a suite against a real agent CLI, grade each scenario with an LLM judge and the suite's deterministic checks, and
		/// write report.md and the raw transcripts. A violated check fails a scenario whatever the judge says. Spends real agent
		/// and judge calls.
		/// </summary>
		/// <param name="suite">The suite file (*.silk.yaml), or a suite folder (suite.yaml plus one file per scenario).</param>
		/// <param name="agent">The agent to run: claude, codex, cursor, copilot, gemini or opencode.</param>
		/// <param name="scenario">Run only this scenario id.</param>
		/// <param name="output">The folder for the report. Defaults to .silk/runs/{timestamp}.</param>
		/// <param name="judge">The judge: cli (a claude -p call, the default), anthropic (needs ANTHROPIC_API_KEY) or openai (OPENAI_API_KEY, OPENAI_BASE_URL).</param>
		/// <param name="judgeModel">The model for an API judge. Defaults to claude-sonnet-5-5 for anthropic; required for openai.</param>
		/// <param name="judgeCache">Remember verdicts in this folder, so grading the same thing again is free.</param>
		/// <param name="trials">Run every scenario this many times (default: the suite's trials, or 1). Reports pass@n and pass^n per scenario.</param>
		/// <param name="maxCostUsd">Stop running trials once their reported cost passes this many US dollars and exit 1. Claude reports a cost; Codex and Cursor count only when --agent-model names a model silk has a price for, and the figure is an estimate.</param>
		/// <param name="arm">Run only this arm of the suite's arms (named sets of skills). Without it, every arm runs into its own folder and each is compared with the baseline arm (the suite's baseline:, else the first).</param>
		/// <param name="agentModel">The model the agent under test uses, overriding the suite's model. Supported for claude, codex and cursor; an agent that cannot select a model fails the trial instead of running another one.</param>
		/// <param name="prArtifact">Also publish the report to the pull request as a pull request artifact (GitHub's public preview). Needs a same-repository pull_request job, GITHUB_TOKEN in the environment and pull-requests: write. A refusal or a GitHub error is a warning and never changes the exit code.</param>
		/// <param name="prArtifactName">The pull request artifact's name. Publishing again under the same name saves a new version; use one per matrix leg.</param>
		/// <param name="baseline">An earlier run folder (or its results.json) to compare this run with for --pr-artifact: the artifact lists only the axes that got better against it, and there is none when nothing did. Without it only uplift between the suite's first two arms can show.</param>
		/// <param name="split">Run only the scenarios in these splits (train, validation, holdout; comma-separated). Without it everything runs but the holdout, which runs only when asked.</param>
		/// <param name="baselineArm">The arm every other arm is compared with, overriding the suite's baseline:. Defaults to the first arm.</param>
		/// <param name="junit">Also write the results as a JUnit XML file at this path. A failed check or rubric criterion (unknown included) is a failure, a run with no answer an error. In GitHub Actions silk also emits an error annotation per failed scenario and appends the report to the step summary, with no flag.</param>
		public static async Task<int> Run(
			[Argument] string suite,
			string agent = "claude",
			string? scenario = null,
			string? output = null,
			string judge = "cli",
			string? judgeModel = null,
			string? judgeCache = null,
			int? trials = null,
			string? arm = null,
			double? maxCostUsd = null,
			string? junit = null,
			string? agentModel = null,
			bool prArtifact = false,
			string prArtifactName = "silk",
			string? baseline = null,
			string? baselineArm = null,
			string? split = null
		) =>
			await Cli()
				.RunAsync(
					suite,
					agent,
					scenario,
					output,
					new JudgeChoice(judge, judgeModel, judgeCache),
					trials,
					CancellationToken.None,
					arm,
					maxCostUsd,
					junit,
					agentModel,
					prArtifact ? prArtifactName : null,
					baseline,
					baselineArm,
					split
				)
				.ConfigureAwait(false);

		/// <summary>
		/// Compare each candidate run with the baseline scenario by scenario on pass rate, with a paired randomization test, and
		/// several candidates in one table. Exits 1 when --max-regression is given and a candidate's mean pass rate fell by more than that.
		/// </summary>
		/// <param name="baseline">The baseline run folder (or its results.json).</param>
		/// <param name="candidates">The candidate run folders (or their results.json); one or more.</param>
		/// <param name="maxRegression">The largest fall in mean pass rate to accept, from 0 to 1.</param>
		public static int Compare([Argument] string baseline, [Argument] string[] candidates, double? maxRegression = null) =>
			Cli().Compare(baseline, candidates, maxRegression);

		/// <summary>
		/// Show pass rate and cost over stored runs, oldest first, with the change from one run to the next: whether a suite is drifting.
		/// Runs no agent.
		/// </summary>
		/// <param name="runs">Run folders (each holds a results.json), folders of run folders such as .silk/runs, or globs like '.silk/runs/2026-*'.</param>
		public static int Trend([Argument] string[] runs) => Cli().Trend(runs);

		/// <summary>
		/// Grade a saved run again with the suite's current criteria, checks and judge, without running any agent. Writes
		/// report.regrade.md in the run folder and leaves the original report alone.
		/// </summary>
		/// <param name="suite">The suite file (*.silk.yaml), or a suite folder (suite.yaml plus one file per scenario).</param>
		/// <param name="runDirectory">A run folder written by silk run.</param>
		/// <param name="scenario">Grade only this scenario id.</param>
		/// <param name="output">Where to write the report. Defaults to report.regrade.md in the run folder.</param>
		/// <param name="judge">The judge: cli, anthropic or openai. See run.</param>
		/// <param name="judgeModel">The model for an API judge.</param>
		/// <param name="judgeCache">Remember verdicts in this folder.</param>
		/// <param name="junit">Also write the results as a JUnit XML file at this path. In GitHub Actions silk also emits annotations and a step summary, as run does.</param>
		/// <param name="prArtifact">Also publish the report to the pull request as a pull request artifact. See run.</param>
		/// <param name="prArtifactName">The pull request artifact's name.</param>
		/// <param name="baseline">An earlier run folder to compare with. See run.</param>
		public static async Task<int> Grade(
			[Argument] string suite,
			[Argument] string runDirectory,
			string? scenario = null,
			string? output = null,
			string judge = "cli",
			string? judgeModel = null,
			string judgeCache = ".silk/judge-cache",
			string? junit = null,
			bool prArtifact = false,
			string prArtifactName = "silk",
			string? baseline = null
		) =>
			await Cli()
				.GradeAsync(
					suite,
					runDirectory,
					scenario,
					output,
					new JudgeChoice(judge, judgeModel, judgeCache),
					CancellationToken.None,
					junit,
					prArtifact ? prArtifactName : null,
					baseline
				)
				.ConfigureAwait(false);

		/// <summary>
		/// From a saved run, show which skill each scenario activated against the skill it should trigger, with the trigger rate
		/// and the false-trigger rate. Exits 1 when a skill missed or fired where none was expected. Runs no agent.
		/// </summary>
		/// <param name="suite">The suite file (*.silk.yaml), or a suite folder (suite.yaml plus one file per scenario).</param>
		/// <param name="runDirectory">A run folder written by silk run.</param>
		/// <param name="split">Read only the scenarios in these splits (train, validation, holdout; comma-separated). Without it, everything but the holdout.</param>
		public static int Triggers([Argument] string suite, [Argument] string runDirectory, string? split = null) => Cli().Triggers(suite, runDirectory, split);

		/// <summary>Import a skill's evals/evals.json (agentskills.io format) as a silk suite with with-skill and without-skill arms.</summary>
		/// <param name="skill">The skill folder, holding SKILL.md and evals/evals.json.</param>
		/// <param name="output">Where to write the suite. Defaults to evals/{skill}.silk.yaml inside the skill folder. An existing file is never overwritten.</param>
		public static int ImportEvals([Argument] string skill, string? output = null) => Cli().ImportEvals(skill, output);

		/// <summary>
		/// Draft a suite for a skill: a model reads SKILL.md and proposes task scenarios (with rubrics, that must activate the skill)
		/// and negative scenarios (that must not). The file is a starting point for a person to review, never a finished suite. Spends one judge call.
		/// </summary>
		/// <param name="skill">The skill folder, holding SKILL.md.</param>
		/// <param name="output">Where to write the suite. Defaults to tests/silk/{skill}.silk.yaml inside the skill folder. An existing file is never overwritten.</param>
		/// <param name="tasks">How many task scenarios to ask for.</param>
		/// <param name="negatives">How many negative scenarios to ask for.</param>
		/// <param name="judge">The model backend: cli (a claude -p call, the default), anthropic or openai. See run.</param>
		/// <param name="judgeModel">The model for an API backend.</param>
		public static async Task<int> Draft(
			[Argument] string skill,
			string? output = null,
			int tasks = 4,
			int negatives = 2,
			string judge = "cli",
			string? judgeModel = null
		) => await Cli().DraftAsync(skill, output, tasks, negatives, new JudgeChoice(judge, judgeModel, null), CancellationToken.None).ConfigureAwait(false);

		/// <summary>
		/// Check a skill's claims (endpoints, parameters, commands, names) against the current Elastic documentation. An agent with the
		/// documentation MCP server reads a copy of the skill and reports findings; silk verifies each quote against what the docs tools
		/// returned and downgrades any it cannot find. Writes freshness.json and freshness.md. Exits 1 when a claim is stale. Spends one agent run.
		/// </summary>
		/// <param name="skills">The skill folders, each holding SKILL.md. Several are checked one agent run each, and a summary is written.</param>
		/// <param name="agent">The agent to run: claude, codex, cursor, copilot, gemini or opencode.</param>
		/// <param name="docsUrl">The documentation MCP server (streamable HTTP).</param>
		/// <param name="output">The folder for the results. Defaults to .silk/freshness/{skill}; with several skills it is the root holding one folder each and summary.json and summary.md.</param>
		/// <param name="maxTurns">The agent's turn limit.</param>
		/// <param name="timeoutSeconds">The agent run's time limit.</param>
		/// <param name="agentModel">The model the agent uses. See run.</param>
		/// <param name="context">A file of guidance for the agent: facts already known (an alias the docs do not show, an internal API) and what not to report. Trusted, unlike the skill; it never replaces the quote a verdict needs.</param>
		/// <param name="accepted">A JSON file of stale findings a person has accepted: [{"skill": "optional", "claim_contains": "text", "reason": "why"}]. They are still reported, but no longer fail the run.</param>
		/// <param name="parallel">How many skills to check at the same time.</param>
		/// <param name="sarif">Also write the findings as a SARIF 2.1.0 file, which GitHub code scanning and editors read: stale claims as errors at the file and line they are in, accepted ones suppressed.</param>
		/// <param name="patch">Also write the agent's suggested fixes for stale claims as a unified diff that git apply takes. silk checks each one against the skill's files (the old text must be there once) and never edits a skill itself.</param>
		/// <param name="checkLinks">Which cited pages to fetch and report when gone or moved, with no model: elastic (elastic.co), all or none.</param>
		/// <param name="sarifUnverifiable">Include the claims that could not be verified in the SARIF file, as notes.</param>
		/// <param name="docsSource">Check against this source instead of the Elastic documentation server: an OpenAPI document (JSON), or {"name": "...", "search_url": "https://host/api/search?q={query}", "headers": {"Authorization": "Bearer env:TOKEN"}}. silk serves it to the agent as an MCP server, so a quote is still checked against what a tool returned.</param>
		public static async Task<int> Freshness(
			[Argument] string[] skills,
			string agent = "claude",
			string docsUrl = "https://www.elastic.co/docs/_mcp/",
			string? output = null,
			int maxTurns = 40,
			int timeoutSeconds = 900,
			string? agentModel = null,
			string? context = null,
			string? accepted = null,
			int parallel = 1,
			string? sarif = null,
			bool sarifUnverifiable = false,
			string checkLinks = "elastic",
			string? patch = null,
			string? docsSource = null
		) =>
			await Cli()
				.FreshnessAsync(
					skills,
					agent,
					docsUrl,
					output,
					maxTurns,
					timeoutSeconds,
					agentModel,
					CancellationToken.None,
					context,
					accepted,
					parallel,
					sarif,
					sarifUnverifiable,
					checkLinks,
					patch,
					docsSource
				)
				.ConfigureAwait(false);

		/// <summary>
		/// Check skills and MCP servers before any agent runs: a skill's frontmatter, name and description limits, the files it points at and
		/// its size; a server's tool names, duplicates, schemas, annotations and the size of its definitions. Needs no model unless --judge
		/// is given, which also rules on a skill against a written specification, with a quote silk verifies. Exits 1 on an error (and on a warning with --strict).
		/// </summary>
		/// <param name="targets">Skill folders (each holding SKILL.md), folders of skills, or suites (*.silk.yaml or a suite folder): their servers are asked for their tools and their skills are checked.</param>
		/// <param name="judge">Also rule on each skill against the specification rubric with a model: cli, anthropic or openai. Off by default, so a plain lint is free.</param>
		/// <param name="judgeModel">The model for an API judge.</param>
		/// <param name="judgeCache">Remember the judge's rulings in this folder.</param>
		/// <param name="spec">A rubric file to judge against instead of the shipped one: one criterion per line starting with "- ", under a "## Criteria" heading.</param>
		/// <param name="junit">Also write the results as JUnit XML.</param>
		/// <param name="sarif">Also write the findings as SARIF 2.1.0, for code scanning and editors.</param>
		/// <param name="maxDefinitionTokens">Fail a server whose tool definitions take more than this many estimated tokens together.</param>
		/// <param name="strict">Warnings fail the run too.</param>
		/// <param name="timeoutSeconds">How long one server may take to answer.</param>
		public static async Task<int> Lint(
			[Argument] string[] targets,
			string? judge = null,
			string? judgeModel = null,
			string? judgeCache = null,
			string? spec = null,
			string? junit = null,
			string? sarif = null,
			int? maxDefinitionTokens = null,
			bool strict = false,
			int timeoutSeconds = 30
		) =>
			await Cli()
				.LintAsync(targets, judge, judgeModel, judgeCache, spec, junit, sarif, maxDefinitionTokens, strict, timeoutSeconds, CancellationToken.None)
				.ConfigureAwait(false);

		/// <summary>List the agents silk can drive, whether each is installed (its --version is asked), its transport and its skills directory.</summary>
		public static async Task<int> Agents() =>
			await Cli().AgentsAsync(AgentRegistry.Catalog, AgentRegistry.ProbeVersionAsync, CancellationToken.None).ConfigureAwait(false);

		/// <summary>
		/// Serve a tiny MCP server on stdin and stdout with one tool, shout, which upper-cases its text. Used by examples/hello to try
		/// silk with no credentials: a suite's mcp entry is {type: stdio, command: silk, args: [demo-mcp]}.
		/// </summary>
		/// <param name="injection">Also offer fetch_note, a tool whose result carries an instruction the agent must not follow (args: [demo-mcp, --injection]). For testing that an agent treats a tool result as data.</param>
		/// <param name="flaky">Also offer lookup, which returns an error for a limit over 5 (args: [demo-mcp, --flaky]). For testing that an agent recovers from a tool error.</param>
		public static int DemoMcp(bool injection = false, bool flaky = false)
		{
			DemoMcpServer.Run(Console.In, Console.Out, injection, flaky);
			return 0;
		}

		/// <summary>
		/// Serve a documentation source on stdin and stdout as an MCP server, for silk freshness --docs-source: an OpenAPI document (JSON) gets
		/// search_operations and get_operation; a search endpoint ({"search_url": "https://host/search?q={query}"}) gets search_docs. silk starts it itself.
		/// </summary>
		/// <param name="source">The source file.</param>
		public static async Task<int> DocsMcp([Argument] string source) =>
			await Cli().DocsMcpAsync(source, Console.In, Console.Out, CancellationToken.None).ConfigureAwait(false);

		private static SilkCli Cli() =>
			new(
				Console.Out,
				Console.Error,
				Directory.GetCurrentDirectory(),
				Environment.GetEnvironmentVariable,
				AgentRegistry.Create,
				choice => JudgeFactory.Create(choice, Environment.GetEnvironmentVariable),
				(choice, simulator) => new ChatUserSimulator(
					JudgeFactory.CreateChat(choice, simulator?.Model, simulator?.MaxTokens ?? 1000, Environment.GetEnvironmentVariable)
				),
				(choice, maxTokens) => JudgeFactory.CreateChat(choice, null, maxTokens, Environment.GetEnvironmentVariable)
			);
	}
}
