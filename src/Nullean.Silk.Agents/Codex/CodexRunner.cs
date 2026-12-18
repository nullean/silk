using System.Globalization;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.Codex;

/// <summary>
/// Drives the real Codex CLI as the agent under test: <c>codex exec --json</c> with only the suite's MCP servers, and
/// <c>--ignore-user-config</c> so the user's own servers, skills and settings stay out (auth still works). Codex has no turn
/// limit flag, so a suite's <c>max_turns</c> is not passed and a <c>max_turns</c> check cannot be verified (Codex reports no turn
/// count): the timeout is the only guard.
/// </summary>
/// <param name="executable">The Codex executable: <c>codex</c> found on PATH, or a path. Tests point it at a fake.</param>
public sealed class CodexRunner(string executable = "codex") : IAgentRunner
{
	/// <inheritdoc />
	public string Name => "codex";

	/// <inheritdoc />
	public string? SkillsDirectory => ".agents/skills";

	/// <summary>
	/// A conversation continues a Codex thread with <c>codex exec resume &lt;thread id&gt;</c>. Codex keeps the thread on disk, so a
	/// conversation's turns leave a session in Codex's own home, which the one-shot runs (<c>--ephemeral</c>) do not.
	/// </summary>
	public bool SupportsConversations => true;

	/// <summary>
	/// <c>--approve-for-me</c> routes approval requests through automatic review so the agent's shell and file tools can run in a
	/// non-interactive session. Machines can forbid <c>approval_policy = never</c> (this one does, through an MDM policy), and
	/// without this every built-in tool call is rejected. The reviewer is a safety layer the Claude runner does not have, so a
	/// risky built-in command can be refused for reasons other than the model's own judgment. MCP tools of the suite are approved
	/// outright, not reviewed.
	/// </summary>
	/// <param name="spec">The trial.</param>
	/// <param name="cancellationToken">Cancels the run.</param>
	public async Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken)
	{
		CodexConfig.Result config;
		try
		{
			config = CodexConfig.Build(spec.McpServers);
		}
		catch (InvalidOperationException e)
		{
			return Transcript.Failed(e.Message);
		}

		List<string> arguments = ["exec", "--json", "--ignore-user-config", "--skip-git-repo-check", "--approve-for-me", "-C", spec.WorkingDirectory,];
		if (!spec.KeepSession && spec.ResumeSessionId is null)
			arguments.Insert(3, "--ephemeral");
		if (spec.Model is { } model)
			arguments.AddRange(["--model", model]);
		foreach (var over in config.Overrides)
		{
			arguments.Add("-c");
			arguments.Add(over);
		}

		// the options belong to exec: `resume` takes none of -C and --approve-for-me, so they stay before it
		if (spec.ResumeSessionId is { } thread)
			arguments.AddRange(["resume", thread]);
		arguments.Add(spec.Prompt);

		Dictionary<string, string?> environment = [];
		foreach (var (key, value) in spec.Environment)
			environment[key] = value;
		foreach (var (key, value) in config.Environment)
			environment[key] = value;
		environment["RUST_LOG"] = "codex_mcp=warn"; // the only place Codex says an MCP server failed to start

		try
		{
			var clock = System.Diagnostics.Stopwatch.StartNew();
			var result = await ProcessRunner.RunAsync(
				executable,
				arguments,
				spec.WorkingDirectory,
				environment,
				spec.Timeout,
				cancellationToken,
				spec.Sandbox
			).ConfigureAwait(false);
			var transcript = CodexStreamParser.Parse(result.StdOut, result.ExitCode, result.StdErr, spec.Model, clock.Elapsed);
			return result.TimedOut
				? transcript with { RunFailed = true, FailureReason = string.Create(CultureInfo.InvariantCulture, $"timed out after {spec.Timeout}") }
				: transcript;
		}
		catch (InvalidOperationException e)
		{
			return Transcript.Failed(e.Message);
		}
	}
}
