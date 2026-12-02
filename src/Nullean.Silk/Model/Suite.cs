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

/// <summary>One scenario: a prompt, what success looks like, and the checks that are facts rather than opinion.</summary>
/// <param name="Id">A stable id, unique within the suite.</param>
/// <param name="Prompt">What the agent is asked. <c>{{run_id}}</c> and <c>{{env.NAME}}</c> are filled in per trial.</param>
/// <param name="SuccessCriteria">Free text the judge grades the run against, as one criterion. May be null when a rubric is given.</param>
/// <param name="Checks">Deterministic checks. A violated check fails the scenario whatever the judge says.</param>
/// <param name="Setup">Shell commands run before the agent, in the suite's folder.</param>
/// <param name="Teardown">Shell commands run after the agent, always.</param>
/// <param name="Rubric">Criteria the judge rules on one by one: pass, fail or unknown, each with a quote as evidence.</param>
public sealed record Scenario(
	string Id,
	string Prompt,
	string? SuccessCriteria,
	IReadOnlyList<Check> Checks,
	IReadOnlyList<string> Setup,
	IReadOnlyList<string> Teardown,
	IReadOnlyList<string>? Rubric = null
)
{
	/// <summary>What the judge grades: the rubric, then the success criteria when both are given. Never empty for a loaded suite.</summary>
	public IReadOnlyList<string> Criteria => [.. Rubric ?? [], .. string.IsNullOrWhiteSpace(SuccessCriteria) ? [] : new[] { SuccessCriteria.Trim() }];
}

/// <summary>A suite file: the environment the agent gets and the scenarios to run in it.</summary>
/// <param name="Name">The suite's name.</param>
/// <param name="Mcp">The MCP servers the agent sees, and only these.</param>
/// <param name="Setup">Shell commands run before every scenario's own setup.</param>
/// <param name="Teardown">Shell commands run after every scenario's own teardown.</param>
/// <param name="MaxTurns">The agent's turn limit.</param>
/// <param name="TimeoutSeconds">How long one agent run may take.</param>
/// <param name="Scenarios">The scenarios, in file order.</param>
/// <param name="Trials">How many times each scenario runs by default.</param>
public sealed record Suite(
	string Name,
	IReadOnlyList<McpServerSpec> Mcp,
	IReadOnlyList<string> Setup,
	IReadOnlyList<string> Teardown,
	int MaxTurns,
	int TimeoutSeconds,
	IReadOnlyList<Scenario> Scenarios,
	int Trials = 1
);
