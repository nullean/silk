using System.Globalization;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.Cursor;

/// <summary>
/// Drives the real Cursor CLI as the agent under test: <c>cursor-agent -p --output-format stream-json</c> in the trial's workspace,
/// with the suite's MCP servers in that workspace's <c>.cursor/mcp.json</c>. Cursor has no turn limit; its turns are counted from the distinct
/// model calls it tags in the stream, so a <c>max_turns</c> check is evaluated after the run, not enforced during it. Cursor also loads the user's own MCP servers, rules and skills from their home: they
/// are not isolated, and every transcript carries a warning saying so.
/// </summary>
/// <param name="executable">The Cursor executable: <c>cursor-agent</c> on PATH, or a path. Tests point it at a fake.</param>
public sealed class CursorRunner(string executable = "cursor-agent") : IAgentRunner
{
	private const string NotIsolated = "Cursor also loads your own user-level MCP servers, rules and skills: this run is not isolated from your Cursor setup.";

	/// <inheritdoc />
	public string Name => "cursor";

	/// <inheritdoc />
	public string? SkillsDirectory => ".cursor/skills";

	/// <summary>A conversation continues a chat with <c>--resume &lt;session id&gt;</c>; Cursor reports the id on every event.</summary>
	public bool SupportsConversations => true;

	/// <summary>
	/// <c>--force</c> lets the agent run its own tools without asking (as Claude's bypassPermissions does), <c>--approve-mcps</c> approves
	/// the suite's servers, and <c>--trust</c> trusts the temporary workspace.
	/// </summary>
	/// <param name="spec">The trial.</param>
	/// <param name="cancellationToken">Cancels the run.</param>
	public async Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken)
	{
		string json;
		try
		{
			json = CursorConfig.Build(spec.McpServers).ToJsonString();
		}
		catch (InvalidOperationException e)
		{
			return Transcript.Failed(e.Message);
		}

		var configDirectory = Path.Combine(spec.WorkingDirectory, ".cursor");
		var configPath = Path.Combine(configDirectory, "mcp.json");
		try
		{
			if (spec.McpServers.Count > 0)
			{
				Directory.CreateDirectory(configDirectory);
				// the file may hold credentials: owner-only, and deleted below
				await File.WriteAllTextAsync(configPath, json, cancellationToken).ConfigureAwait(false);
				if (!OperatingSystem.IsWindows())
					File.SetUnixFileMode(configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			}

			List<string> arguments = ["-p", "--output-format", "stream-json", "--force", "--approve-mcps", "--trust", "--workspace", spec.WorkingDirectory,];
			if (spec.Model is { } model)
				arguments.AddRange(["--model", model]);
			if (spec.ResumeSessionId is { } session)
				arguments.AddRange(["--resume", session]);
			arguments.Add(spec.Prompt);
			var result = await ProcessRunner.RunAsync(
				executable,
				arguments,
				spec.WorkingDirectory,
				spec.Environment.ToDictionary(e => e.Key, e => (string?)e.Value),
				spec.Timeout,
				cancellationToken,
				spec.Sandbox
			).ConfigureAwait(false);
			var transcript = CursorStreamParser.Parse(result.StdOut, result.ExitCode, result.StdErr, [.. spec.McpServers.Select(s => s.Name)], spec.Model);
			transcript = transcript with { Warnings = [NotIsolated] };
			return result.TimedOut
				? transcript with { RunFailed = true, FailureReason = string.Create(CultureInfo.InvariantCulture, $"timed out after {spec.Timeout}") }
				: transcript;
		}
		catch (InvalidOperationException e)
		{
			return Transcript.Failed(e.Message);
		}
		finally
		{
			try
			{
				File.Delete(configPath);
			}
			catch (IOException)
			{
				// the workspace is deleted after the trial anyway
			}
		}
	}
}
