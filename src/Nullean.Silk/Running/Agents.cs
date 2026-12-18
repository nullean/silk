using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Running;

/// <summary>An MCP server with every <c>env:</c> reference resolved. It prints as its name only, so a secret never lands in a log.</summary>
public sealed class ResolvedMcpServer
{
	/// <summary>Creates a resolved server.</summary>
	/// <param name="name">The name the agent knows the server by.</param>
	/// <param name="type">http, sse or stdio.</param>
	/// <param name="url">The endpoint, for http and sse.</param>
	/// <param name="command">The executable, for stdio.</param>
	/// <param name="args">The arguments, for stdio.</param>
	/// <param name="headers">HTTP headers.</param>
	/// <param name="env">Environment variables for a stdio server.</param>
	public ResolvedMcpServer(
		string name,
		string type,
		string? url,
		string? command,
		IReadOnlyList<string> args,
		IReadOnlyDictionary<string, string> headers,
		IReadOnlyDictionary<string, string> env
	)
	{
		Name = name;
		Type = type;
		Url = url;
		Command = command;
		Args = args;
		Headers = headers;
		Env = env;
	}

	/// <summary>The name the agent knows the server by.</summary>
	public string Name { get; }

	/// <summary>http, sse or stdio.</summary>
	public string Type { get; }

	/// <summary>The endpoint, for http and sse.</summary>
	public string? Url { get; }

	/// <summary>The executable, for stdio.</summary>
	public string? Command { get; }

	/// <summary>The arguments, for stdio.</summary>
	public IReadOnlyList<string> Args { get; }

	/// <summary>HTTP headers. May hold credentials.</summary>
	public IReadOnlyDictionary<string, string> Headers { get; }

	/// <summary>Environment variables for a stdio server. May hold credentials.</summary>
	public IReadOnlyDictionary<string, string> Env { get; }

	/// <inheritdoc />
	public override string ToString() => Name;
}

/// <summary>Everything an agent needs for one trial.</summary>
/// <param name="Prompt">The prompt, with placeholders filled in.</param>
/// <param name="WorkingDirectory">A fresh, empty directory the agent runs in.</param>
/// <param name="McpServers">The MCP servers the agent may see, and only these.</param>
/// <param name="MaxTurns">The agent's turn limit.</param>
/// <param name="Timeout">How long the run may take.</param>
/// <param name="Environment">Extra environment variables for the agent process.</param>
/// <param name="Sandbox">Where the agent runs, or null for directly on the host. A runner that cannot be sandboxed fails the trial when this is set.</param>
/// <param name="Skills">The skills already copied into the workspace for this agent. For information; a runner needs nothing more.</param>
/// <param name="Model">The model the agent should use, or null for its own default. A runner that cannot select a model fails the trial rather than run another one.</param>
/// <param name="ResumeSessionId">The session to continue, for the second and later turns of a conversation; null starts a new one.</param>
/// <param name="KeepSession">True for every turn of a conversation: the agent must keep the session so a later turn can continue it (an agent that discards sessions by default must not).</param>
public sealed record TrialSpec(
	string Prompt,
	string WorkingDirectory,
	IReadOnlyList<ResolvedMcpServer> McpServers,
	int MaxTurns,
	TimeSpan Timeout,
	IReadOnlyDictionary<string, string> Environment,
	IReadOnlyList<string>? Skills = null,
	ISandbox? Sandbox = null,
	string? Model = null,
	string? ResumeSessionId = null,
	bool KeepSession = false
);

/// <summary>Runs one real agent for one trial and says what it did.</summary>
public interface IAgentRunner
{
	/// <summary>The name a suite or command line uses for this agent.</summary>
	string Name { get; }

	/// <summary>
	/// Where the agent looks for project skills, relative to its working directory (for example <c>.claude/skills</c>), or null
	/// when this runner has no verified skills directory, so a suite that gives it skills fails instead of silently running without.
	/// </summary>
	string? SkillsDirectory => null;

	/// <summary>
	/// Whether the runner reports a session id and can continue it (<see cref="TrialSpec.ResumeSessionId"/>), which a conversation
	/// scenario needs. False when it cannot, so a conversation fails instead of silently restarting every turn from nothing.
	/// </summary>
	bool SupportsConversations => false;

	/// <summary>Runs the agent. A failed run is a transcript with <see cref="Transcript.RunFailed"/>, not an exception.</summary>
	/// <param name="spec">The trial.</param>
	/// <param name="cancellationToken">Cancels the run.</param>
	Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken);
}
