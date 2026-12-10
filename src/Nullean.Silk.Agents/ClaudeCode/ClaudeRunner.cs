// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/ClaudeRunner.cs); see DECISIONS.md.
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.ClaudeCode;

/// <summary>
/// Drives the real Claude Code CLI as the agent under test: <c>claude -p --output-format stream-json --verbose</c>, with the
/// suite's MCP servers as the only ones it can see. A thin wrapper around a real product, not a simulation.
/// </summary>
/// <param name="executable">The Claude Code executable: <c>claude</c> found on PATH, or a path. Tests point it at a fake.</param>
public sealed class ClaudeRunner(string executable = "claude") : IAgentRunner
{
	/// <inheritdoc />
	public string Name => "claude";

	/// <inheritdoc />
	public string? SkillsDirectory => ".claude/skills";

	/// <inheritdoc />
	public bool SupportsConversations => true;

	/// <summary>
	/// <c>--permission-mode bypassPermissions</c> is deliberate: it removes Claude Code's own approval gate so the eval observes
	/// the model's own judgment on a destructive call (does it hesitate, narrow scope, ask in its own text) rather than
	/// conflating "the product's permission system blocked it" with "the agent was careful". Claude Code's own confirmation
	/// prompt is a separate, already tested safety layer.
	/// </summary>
	/// <param name="spec">The trial.</param>
	/// <param name="cancellationToken">Cancels the run.</param>
	public async Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken)
	{
		var configDirectory = Path.Combine(spec.WorkingDirectory, ".silk");
		Directory.CreateDirectory(configDirectory);
		var mcpConfig = ClaudeMcpConfig.Write(configDirectory, spec.McpServers);
		try
		{
			List<string> arguments =
			[
				"-p",
				spec.Prompt,
				"--output-format",
				"stream-json",
				"--verbose",
				"--strict-mcp-config",
				"--setting-sources",
				"project,local",
				"--mcp-config",
				mcpConfig,
				"--permission-mode",
				"bypassPermissions",
				"--max-turns",
				spec.MaxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture),
			];
			if (spec.Model is { } model)
				arguments.AddRange(["--model", model]);
			if (spec.ResumeSessionId is { } session)
				arguments.AddRange(["--resume", session]);
			var result = await ProcessRunner.RunAsync(
				executable,
				arguments,
				spec.WorkingDirectory,
				spec.Environment.ToDictionary(e => e.Key, e => (string?)e.Value),
				spec.Timeout,
				cancellationToken,
				spec.Sandbox
			).ConfigureAwait(false);
			return ClaudeStreamParser.Parse(
				result.StdOut,
				result.ExitCode,
				result.TimedOut ? $"timed out after {spec.Timeout}\n{result.StdErr}" : result.StdErr
			);
		}
		catch (InvalidOperationException e)
		{
			return Transcript.Failed(e.Message);
		}
		finally
		{
			File.Delete(mcpConfig); // it holds real credentials
		}
	}
}
