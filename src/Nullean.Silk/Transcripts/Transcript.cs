using System.Text.Json.Nodes;

namespace Nullean.Silk.Transcripts;

/// <summary>One tool call the agent made, with the result it got back when the transcript shows one.</summary>
/// <param name="Id">The agent's id for the call, used to pair the call with its result.</param>
/// <param name="Server">The MCP server that served the tool, or null for a built-in tool.</param>
/// <param name="Name">The bare tool name, without any server prefix the agent added.</param>
/// <param name="Input">The arguments the agent passed.</param>
/// <param name="Result">The text of the tool's result, or null when none was seen.</param>
/// <param name="IsError">True or false when a result was seen and said so; null when no result was seen.</param>
public sealed record ToolCall(string Id, string? Server, string Name, JsonNode? Input, string? Result, bool? IsError)
{
	/// <summary><c>server/tool</c> for an MCP tool, the bare name for a built-in one.</summary>
	public string Qualified => Server is null ? Name : $"{Server}/{Name}";

	/// <summary>
	/// Whether this call is the tool <paramref name="spec"/> names: <c>server/tool</c> matches exactly, a bare <c>tool</c>
	/// matches that tool on any server.
	/// </summary>
	/// <param name="spec">A tool as written in a suite file.</param>
	public bool Matches(string spec) =>
		spec.Contains('/', StringComparison.Ordinal)
			? string.Equals(spec, Qualified, StringComparison.Ordinal)
			: string.Equals(spec, Name, StringComparison.Ordinal);
}

/// <summary>What a run cost, as far as the agent reports it. Every field is null when the agent did not say.</summary>
/// <param name="InputTokens">Input tokens.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="CachedTokens">Input tokens served from the prompt cache.</param>
/// <param name="CostUsd">The cost in US dollars.</param>
/// <param name="Turns">The number of agent turns.</param>
/// <param name="Duration">The wall-clock time the agent reports, or silk measured when the agent reports none.</param>
/// <param name="Model">The model the cost was priced for, when silk estimated it.</param>
/// <param name="CostEstimated">True when <paramref name="CostUsd"/> was computed from silk's price table, not reported by the agent.</param>
public sealed record Usage(
	long? InputTokens,
	long? OutputTokens,
	long? CachedTokens,
	double? CostUsd,
	int? Turns,
	TimeSpan? Duration,
	string? Model = null,
	bool CostEstimated = false
);

/// <summary>One exchange of a conversation: what the simulated user said, and what the agent did and answered.</summary>
/// <param name="User">The user's message.</param>
/// <param name="Assistant">The agent's final answer for this turn, or null when it gave none.</param>
/// <param name="ToolCalls">The tool calls the agent made in this turn.</param>
public sealed record Turn(string User, string? Assistant, IReadOnlyList<ToolCall> ToolCalls);

/// <summary>What an agent did in one run, normalized so checks, judging and reports do not depend on which agent ran.</summary>
/// <param name="RawOutput">The agent's output exactly as received.</param>
/// <param name="ToolCalls">The tool calls, in order.</param>
/// <param name="FinalAnswer">The agent's final answer, or null if the run produced none.</param>
/// <param name="RunFailed">True when the run did not complete normally.</param>
/// <param name="FailureReason">Why it failed, when it did.</param>
/// <param name="Usage">Token, cost and turn counts, when reported.</param>
/// <param name="McpErrors">MCP servers the agent reported as not connected. A non-empty list fails the trial.</param>
/// <param name="Warnings">Non-fatal problems the agent reported, such as a policy that forced a safer setting. Shown in the report.</param>
/// <param name="Turns">The exchanges of a conversation, in order, or null for a single-prompt run. <paramref name="ToolCalls"/> then holds every turn's calls and <paramref name="FinalAnswer"/> the last turn's answer.</param>
/// <param name="SessionId">The agent's id for the session, when it reports one, so a later turn can continue it.</param>
/// <param name="Termination">Why a conversation ended (done, stuck, max_turns, max_tokens, max_duration or agent_error), or null for a single-prompt run.</param>
public sealed record Transcript(
	string RawOutput,
	IReadOnlyList<ToolCall> ToolCalls,
	string? FinalAnswer,
	bool RunFailed,
	string? FailureReason,
	Usage? Usage = null,
	IReadOnlyList<string>? McpErrors = null,
	IReadOnlyList<string>? Warnings = null,
	IReadOnlyList<Turn>? Turns = null,
	string? SessionId = null,
	string? Termination = null
)
{
	/// <summary>Whether any call matches the tool <paramref name="spec"/>.</summary>
	/// <param name="spec">A tool as written in a suite file.</param>
	public bool Called(string spec) => ToolCalls.Any(c => c.Matches(spec));

	/// <summary>A transcript for a trial that never produced agent output.</summary>
	/// <param name="reason">Why the trial failed.</param>
	public static Transcript Failed(string reason) => new("", [], null, RunFailed: true, reason);
}
