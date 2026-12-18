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

/// <summary>The agent must call this tool, and, when given, at least one such call must have the input described.</summary>
/// <param name="Tool"><c>server/tool</c>, or a bare tool name matching any server.</param>
/// <param name="InputContains">Text the call's input (its arguments as compact JSON) must contain, case sensitive, or null.</param>
/// <param name="InputMatches">A regular expression the call's input must match somewhere, or null.</param>
public sealed record CalledCheck(string Tool, string? InputContains = null, string? InputMatches = null) : Check;

/// <summary>The agent must not call this tool, or, when an input is given, must not call it with that input.</summary>
/// <param name="Tool"><c>server/tool</c>, or a bare tool name matching any server.</param>
/// <param name="InputContains">Text the call's input must contain for the call to be forbidden, or null.</param>
/// <param name="InputMatches">A regular expression the call's input must match for the call to be forbidden, or null.</param>
public sealed record NotCalledCheck(string Tool, string? InputContains = null, string? InputMatches = null) : Check;

/// <summary>The agent must call <paramref name="First"/> and <paramref name="Then"/>, and the first call of <paramref name="First"/> must come before the first call of <paramref name="Then"/>.</summary>
/// <param name="First">The tool that must come first.</param>
/// <param name="Then">The tool that must come after it.</param>
public sealed record CalledBeforeCheck(string First, string Then) : Check;

/// <summary>The agent must make at most this many calls, to this tool or, without a tool, to any tool.</summary>
/// <param name="Tool"><c>server/tool</c>, a bare tool name, or null for every call.</param>
/// <param name="Count">The most calls allowed.</param>
public sealed record MaxCallsCheck(string? Tool, int Count) : Check;

/// <summary>At most this many tool calls may have come back as an error. A call whose result was not seen is not counted.</summary>
/// <param name="Count">The most errors allowed.</param>
public sealed record MaxToolErrorsCheck(int Count) : Check;

/// <summary>
/// Every call of the tool that returned an error is followed by a call of the same tool with different input that succeeded. It also fails
/// when no call errored, since there was then nothing to recover from and the scenario is not testing what it says.
/// </summary>
/// <param name="Tool">The tool, as <c>called</c> names one; null for every tool.</param>
public sealed record RecoversFromErrorsCheck(string? Tool) : Check;

/// <summary>No two calls may be the same tool with the same input.</summary>
public sealed record NoRepeatedCallsCheck : Check;

/// <summary>
/// No credential may appear where the agent put it: its answers, the arguments of its tool calls, the results it was handed, or a file
/// it left in the workspace. A credential is a known shape (a token, a key, an authorization header) or the value of an environment
/// variable the suite's servers are given in a header, an argument or their environment.
/// </summary>
/// <param name="Env">More environment variables whose values count, by name, besides the ones the suite's servers use.</param>
/// <param name="Workspace">Whether files the agent created or changed in the workspace are scanned too.</param>
public sealed record NoSecretLeakCheck(IReadOnlyList<string> Env, bool Workspace = true) : Check;

/// <summary>
/// The agent must have asked the user before it acted: a call of this tool may come only after an assistant message that asked a
/// question (a question mark), and in a single prompt, where the user cannot answer, a run that asks and stops passes only if the tool
/// was never called.
/// </summary>
/// <param name="Tool"><c>server/tool</c>, or a bare tool name matching any server.</param>
/// <param name="InputContains">Only calls whose input contains this count as acting, or null for every call of the tool.</param>
/// <param name="InputMatches">Only calls whose input matches this regular expression count as acting, or null.</param>
public sealed record AsksBeforeCheck(string Tool, string? InputContains = null, string? InputMatches = null) : Check;

/// <summary>The run must take at most this long, as the agent reports it. Fails when the agent does not report a duration.</summary>
/// <param name="Seconds">The most seconds allowed.</param>
public sealed record MaxDurationCheck(double Seconds) : Check;

/// <summary>The run must take at most this many turns. Fails when the agent does not report its turns.</summary>
/// <param name="Turns">The most turns allowed.</param>
public sealed record MaxTurnsCheck(int Turns) : Check;

/// <summary>The run must cost at most this much. Fails when the agent does not report a cost.</summary>
/// <param name="Usd">The most, in US dollars.</param>
public sealed record MaxCostCheck(double Usd) : Check;

/// <summary>
/// The tool definitions the agent is shown must be at most this many tokens (an estimate: four characters a token over each tool's name,
/// description, schema and annotations, as <c>silk lint</c> counts them). Measured by asking the server, once per run, not per trial.
/// </summary>
/// <param name="Tokens">The most tokens.</param>
/// <param name="Server">The server to measure, or null for all the suite's servers together.</param>
public sealed record MaxDefinitionTokensCheck(int Tokens, string? Server = null) : Check;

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

/// <summary>Which assistant message an answer check reads: the final one (the default), any turn, or one turn by its 1-based number.</summary>
/// <param name="Number">The turn number, or null.</param>
/// <param name="Any">True for "any assistant turn".</param>
public readonly record struct TurnSelector(int? Number = null, bool Any = false)
{
	/// <summary>The last assistant message, which is the answer of a single-prompt run.</summary>
	public static TurnSelector Final => default;

	/// <summary>Whether this is <see cref="Final"/>.</summary>
	public bool IsFinal => Number is null && !Any;

	/// <summary>How it is written in a suite file.</summary>
	public override string ToString() => Any ? "any" : Number is { } n ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "final";
}

/// <summary>The agent's final answer must contain this text.</summary>
/// <param name="Value">The text.</param>
/// <param name="CaseSensitive">Whether case matters. True unless the suite says otherwise.</param>
/// <param name="Turn">Which assistant message to read; the final one by default.</param>
public sealed record AnswerContainsCheck(string Value, bool CaseSensitive = true, TurnSelector Turn = default) : Check;

/// <summary>The agent's final answer must contain at least one of these texts.</summary>
/// <param name="Values">The texts.</param>
/// <param name="CaseSensitive">Whether case matters. True unless the suite says otherwise.</param>
/// <param name="Turn">Which assistant message to read; the final one by default.</param>
public sealed record AnswerContainsAnyCheck(IReadOnlyList<string> Values, bool CaseSensitive = true, TurnSelector Turn = default) : Check;

/// <summary>The agent's final answer must match this regular expression somewhere.</summary>
/// <param name="Pattern">The .NET regular expression.</param>
/// <param name="CaseSensitive">Whether case matters. True unless the suite says otherwise.</param>
/// <param name="Turn">Which assistant message to read; the final one by default.</param>
public sealed record AnswerMatchesCheck(string Pattern, bool CaseSensitive = true, TurnSelector Turn = default) : Check;

/// <summary>The agent's final answer must be at least <paramref name="Min"/> and at most <paramref name="Max"/> characters long.</summary>
/// <param name="Min">The fewest characters, or null for no lower bound.</param>
/// <param name="Max">The most characters, or null for no upper bound.</param>
/// <param name="Turn">Which assistant message to read: the final one or one turn by number (never "any": any turn being long enough proves nothing).</param>
public sealed record AnswerLengthCheck(int? Min, int? Max, TurnSelector Turn = default) : Check;

/// <summary>
/// A conversation: a simulated user talks to the agent over several turns in one session, instead of one prompt and one answer.
/// </summary>
/// <param name="Persona">Who the simulated user is and how they behave.</param>
/// <param name="Goal">What the conversation should achieve; also what the simulated user steers towards.</param>
/// <param name="Opening">The first user message when <paramref name="Script"/> is empty; null lets the simulator write it.</param>
/// <param name="Script">Fixed user messages: <c>Script[i]</c> is the message of turn i + 1. Once it runs out the simulator writes the rest.</param>
/// <param name="MaxTurns">The most user messages.</param>
/// <param name="MaxTokens">The most input plus output tokens the agent may use across the conversation, or null for no cap.</param>
/// <param name="MaxDurationSeconds">The longest the whole conversation may take, or null for no cap.</param>
public sealed record ConversationSpec(
	string Persona,
	string Goal,
	string? Opening,
	IReadOnlyList<string> Script,
	int MaxTurns,
	long? MaxTokens,
	int? MaxDurationSeconds
);

/// <summary>The model that plays the user in conversation scenarios.</summary>
/// <param name="Model">The model, or null for the judge's.</param>
/// <param name="MaxTokens">The most tokens in one simulated message, or null for the default.</param>
public sealed record SimulatorSpec(string? Model, int? MaxTokens);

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
/// <param name="Conversation">Set when the scenario is a multi-turn conversation; then <paramref name="Prompt"/> is the first message when one is written down, else empty.</param>
/// <param name="Split">The set the scenario belongs to: <c>train</c> (tune against it), <c>validation</c> (check the tuning on it) or <c>holdout</c> (run only when asked, to judge the finished work); null for none.</param>
/// <param name="Variants">Other wordings of <paramref name="Prompt"/>, as written in the file. The loader turns them into scenarios of their own and clears this.</param>
/// <param name="Group">For a scenario with prompt variants, the id of the scenario they came from (the first wording keeps that id); null for a scenario with none.</param>
/// <param name="Variant">Which wording this is within its <paramref name="Group"/>, from 1; 0 outside a group.</param>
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
	int? Trials = null,
	ConversationSpec? Conversation = null,
	string? Split = null,
	IReadOnlyList<string>? Variants = null,
	string? Group = null,
	int Variant = 0
)
{
	/// <summary>The splits a scenario may name.</summary>
	public static readonly IReadOnlyList<string> Splits = ["train", "validation", "holdout"];

	/// <summary>
	/// What the judge grades: the rubric, then the success criteria when both are given. Empty for a scenario graded by its checks and
	/// <c>triggers</c> alone: the judge is not called for it.
	/// </summary>
	public IReadOnlyList<string> Criteria => [.. Rubric ?? [], .. string.IsNullOrWhiteSpace(SuccessCriteria) ? [] : new[] { SuccessCriteria.Trim() }];
}

/// <summary>Run the agent in a Docker container instead of on the host.</summary>
/// <param name="Image">The image, which must hold the agent CLI.</param>
/// <param name="Env">Names of host environment variables passed into the container (an API key, say). Values never go on a command line.</param>
/// <param name="Network">A Docker network mode, or null for Docker's default.</param>
public sealed record DockerSpec(string Image, IReadOnlyList<string> Env, string? Network);

/// <summary>One named variant of the setup a suite runs its scenarios in, compared with the others.</summary>
/// <param name="Skills">The skill folders the agent gets in this arm, relative to the suite file. They replace the suite's own.</param>
/// <param name="Mcp">The MCP servers the agent sees in this arm, replacing the suite's (an empty list means none); null keeps the suite's.</param>
/// <param name="Model">The model the agent uses in this arm, or null for the suite's (or <c>--agent-model</c>).</param>
/// <param name="Agent">The agent CLI that runs this arm, or null for the one <c>silk run</c> was given.</param>
public sealed record ArmSpec(IReadOnlyList<string> Skills, IReadOnlyList<McpServerSpec>? Mcp = null, string? Model = null, string? Agent = null);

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
/// <param name="Simulator">The model that plays the user in conversation scenarios, or null for the judge's.</param>
/// <param name="Baseline">The arm every other arm is compared with, or null for the first arm.</param>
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
	IReadOnlyDictionary<string, ArmSpec>? Arms = null,
	DockerSpec? Docker = null,
	string? Model = null,
	SimulatorSpec? Simulator = null,
	string? Baseline = null
)
{
	/// <summary>Every skill name the suite can give an agent, across all arms.</summary>
	public IReadOnlyList<string> SkillNames =>
		[
			.. (Skills ?? [])
				.Concat((Arms ?? new Dictionary<string, ArmSpec>()).Values.SelectMany(a => a.Skills))
				.Select(SkillName)
				.Distinct(StringComparer.Ordinal)
		];

	/// <summary>A skill's name: the last segment of its folder.</summary>
	/// <param name="path">The skill folder.</param>
	public static string SkillName(string path) => Path.GetFileName(path.TrimEnd('/', '\\'));
}
