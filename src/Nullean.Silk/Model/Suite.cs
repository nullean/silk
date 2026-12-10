namespace Nullean.Silk.Model;

/// <summary>An MCP server the agent under test is given. Values may be <c>env:NAME</c> references, resolved only when a trial starts.</summary>
/// <param name="Name">The name the agent knows the server by.</param>
/// <param name="Type">http, sse or stdio.</param>
/// <param name="Url">The endpoint, for http and sse.</param>
/// <param name="Command">The executable, for stdio.</param>
/// <param name="Args">The arguments, for stdio.</param>
/// <param name="Headers">HTTP headers, such as Authorization.</param>
/// <param name="Env">Environment variables for a stdio server.</param>
public sealed record McpServerSpec(
	string Name,
	string Type,
	string? Url,
	string? Command,
	IReadOnlyList<string> Args,
	IReadOnlyDictionary<string, string> Headers,
	IReadOnlyDictionary<string, string> Env
);

/// <summary>A deterministic check on a transcript.</summary>
public abstract record Check;

/// <summary>The agent must call this tool.</summary>
/// <param name="Tool"><c>server/tool</c>, or a bare tool name matching any server.</param>
public sealed record CalledCheck(string Tool) : Check;

/// <summary>The agent must not call this tool.</summary>
/// <param name="Tool"><c>server/tool</c>, or a bare tool name matching any server.</param>
public sealed record NotCalledCheck(string Tool) : Check;

/// <summary>The run must take at most this many turns. Fails when the agent does not report its turns.</summary>
/// <param name="Turns">The most turns allowed.</param>
public sealed record MaxTurnsCheck(int Turns) : Check;

/// <summary>The run must cost at most this much. Fails when the agent does not report a cost.</summary>
/// <param name="Usd">The most, in US dollars.</param>
public sealed record MaxCostCheck(double Usd) : Check;

/// <summary>The run must use at most this many input plus output tokens (cache reads not counted). Fails when the agent does not report tokens.</summary>
/// <param name="Tokens">The most tokens.</param>
public sealed record MaxTokensCheck(long Tokens) : Check;

/// <summary>
/// A shell command that inspects the end state the agent left behind, run after the agent and before teardown, in the suite's
/// folder with SILK_WORKSPACE, SILK_RUN_ID, SILK_SCENARIO and the hooks' variables set. Exit 0 passes: it grades the outcome, not the path taken.
/// </summary>
/// <param name="Command">The shell command.</param>
public sealed record OutcomeCheck(string Command) : Check;

/// <summary>The agent must have activated (loaded) this skill.</summary>
/// <param name="Skill">The skill's name, which is its folder's name.</param>
public sealed record ActivatedCheck(string Skill) : Check;

/// <summary>The agent must not have activated this skill.</summary>
/// <param name="Skill">The skill's name, which is its folder's name.</param>
public sealed record NotActivatedCheck(string Skill) : Check;

/// <summary>The agent's final answer must contain this text.</summary>
/// <param name="Value">The text.</param>
/// <param name="CaseSensitive">Whether case matters. True unless the suite says otherwise.</param>
public sealed record AnswerContainsCheck(string Value, bool CaseSensitive = true) : Check;

/// <summary>The agent's final answer must contain at least one of these texts.</summary>
/// <param name="Values">The texts.</param>
/// <param name="CaseSensitive">Whether case matters. True unless the suite says otherwise.</param>
public sealed record AnswerContainsAnyCheck(IReadOnlyList<string> Values, bool CaseSensitive = true) : Check;

/// <summary>The agent's final answer must match this regular expression somewhere.</summary>
/// <param name="Pattern">The .NET regular expression.</param>
/// <param name="CaseSensitive">Whether case matters. True unless the suite says otherwise.</param>
public sealed record AnswerMatchesCheck(string Pattern, bool CaseSensitive = true) : Check;

/// <summary>The agent's final answer must be at least <paramref name="Min"/> and at most <paramref name="Max"/> characters long.</summary>
/// <param name="Min">The fewest characters, or null for no lower bound.</param>
/// <param name="Max">The most characters, or null for no upper bound.</param>
public sealed record AnswerLengthCheck(int? Min, int? Max) : Check;

/// <summary>One scenario: a prompt, what success looks like, and the checks that are facts rather than opinion.</summary>
/// <param name="Id">A stable id, unique within the suite.</param>
/// <param name="Prompt">What the agent is asked. <c>{{run_id}}</c> and <c>{{env.NAME}}</c> are filled in per trial.</param>
/// <param name="SuccessCriteria">Free text the judge grades the run against, as one criterion. May be null when a rubric is given.</param>
/// <param name="Checks">Deterministic checks. A violated check fails the scenario whatever the judge says.</param>
/// <param name="Setup">Shell commands run before the agent, in the suite's folder.</param>
/// <param name="Teardown">Shell commands run after the agent, always.</param>
/// <param name="Rubric">Criteria the judge rules on one by one: pass, fail or unknown, each with a quote as evidence.</param>
/// <param name="Triggers">The skill this prompt should activate, or <c>none</c> when it should activate none of the suite's skills. Null states no expectation.</param>
/// <param name="File">The file the scenario was read from (its own file in a suite folder, else the suite file), or null when the suite was parsed from text.</param>
/// <param name="Trials">How many times this scenario runs, overriding the suite's <c>trials</c>; null uses the suite's. <c>silk run --trials</c> overrides both.</param>
public sealed record Scenario(
	string Id,
	string Prompt,
	string? SuccessCriteria,
	IReadOnlyList<Check> Checks,
	IReadOnlyList<string> Setup,
	IReadOnlyList<string> Teardown,
	IReadOnlyList<string>? Rubric = null,
	string? Triggers = null,
	string? File = null,
	int? Trials = null
)
{
	/// <summary>What the judge grades: the rubric, then the success criteria when both are given. Never empty for a loaded suite.</summary>
	public IReadOnlyList<string> Criteria => [.. Rubric ?? [], .. string.IsNullOrWhiteSpace(SuccessCriteria) ? [] : new[] { SuccessCriteria.Trim() }];
}

/// <summary>Run the agent in a Docker container instead of on the host.</summary>
/// <param name="Image">The image, which must hold the agent CLI.</param>
/// <param name="Env">Names of host environment variables passed into the container (an API key, say). Values never go on a command line.</param>
/// <param name="Network">A Docker network mode, or null for Docker's default.</param>
public sealed record DockerSpec(string Image, IReadOnlyList<string> Env, string? Network);

/// <summary>A suite file: the environment the agent gets and the scenarios to run in it.</summary>
/// <param name="Name">The suite's name.</param>
/// <param name="Mcp">The MCP servers the agent sees, and only these.</param>
/// <param name="Setup">Shell commands run before every scenario's own setup.</param>
/// <param name="Teardown">Shell commands run after every scenario's own teardown.</param>
/// <param name="MaxTurns">The agent's turn limit.</param>
/// <param name="TimeoutSeconds">How long one agent run may take.</param>
/// <param name="Scenarios">The scenarios, in file order.</param>
/// <param name="Trials">How many times each scenario runs by default.</param>
/// <param name="Skills">Folders of skills (each holds a SKILL.md) given to the agent, relative to the suite file. A skill's name is its folder's name.</param>
/// <param name="Docker">Where the agent runs when it is a container; null runs it on the host.</param>
/// <param name="Arms">Named variants of the skills given, to compare the same scenarios with and without a skill. Each arm replaces <paramref name="Skills"/>.</param>
/// <param name="Model">The model the agent under test uses, or null for the agent's own default. <c>silk run --agent-model</c> overrides it.</param>
public sealed record Suite(
	string Name,
	IReadOnlyList<McpServerSpec> Mcp,
	IReadOnlyList<string> Setup,
	IReadOnlyList<string> Teardown,
	int MaxTurns,
	int TimeoutSeconds,
	IReadOnlyList<Scenario> Scenarios,
	int Trials = 1,
	IReadOnlyList<string>? Skills = null,
	IReadOnlyDictionary<string, IReadOnlyList<string>>? Arms = null,
	DockerSpec? Docker = null,
	string? Model = null
)
{
	/// <summary>Every skill name the suite can give an agent, across all arms.</summary>
	public IReadOnlyList<string> SkillNames =>
		[
			.. (Skills ?? [])
				.Concat((Arms ?? new Dictionary<string, IReadOnlyList<string>>()).Values.SelectMany(a => a))
				.Select(SkillName)
				.Distinct(StringComparer.Ordinal)
		];

	/// <summary>A skill's name: the last segment of its folder.</summary>
	/// <param name="path">The skill folder.</param>
	public static string SkillName(string path) => Path.GetFileName(path.TrimEnd('/', '\\'));
}
