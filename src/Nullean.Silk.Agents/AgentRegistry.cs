using Nullean.Silk.Agents.Acp;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents;

/// <summary>What silk knows about an agent without running it.</summary>
/// <param name="Name">The name a command line uses.</param>
/// <param name="Executable">The program silk starts.</param>
/// <param name="Transport">native (its own stream format) or acp (Agent Client Protocol).</param>
/// <param name="SkillsDirectory">Where it finds project skills, or null when silk has no verified directory.</param>
public sealed record AgentInfo(string Name, string Executable, string Transport, string? SkillsDirectory);

/// <summary>The agents silk knows how to drive, by the name a command line uses.</summary>
public static class AgentRegistry
{
	/// <summary>The names of the available agents.</summary>
	public static IReadOnlyList<string> Names { get; } = ["claude", "codex", "cursor", "gemini", "copilot", "opencode"];

	/// <summary>Every agent with its executable, transport and skills directory.</summary>
	public static IReadOnlyList<AgentInfo> Catalog { get; } =
	[
		.. Names.Select(
			n => new AgentInfo(n, n == "cursor" ? "cursor-agent" : n, n is "claude" or "codex" or "cursor" ? "native" : "acp", Create(n)!.SkillsDirectory)
		),
	];

	/// <summary>Asks an executable for its version with <c>--version</c>.</summary>
	/// <param name="executable">The program.</param>
	/// <param name="cancellationToken">Cancels the probe.</param>
	/// <returns>The first line it printed, or null when it is not installed or did not answer.</returns>
	public static async Task<string?> ProbeVersionAsync(string executable, CancellationToken cancellationToken)
	{
		try
		{
			var result = await ProcessRunner.RunAsync(executable, ["--version"], null, null, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
			if (result.TimedOut || result.ExitCode != 0)
				return null;
			var line = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
			return string.IsNullOrEmpty(line) ? "(no version printed)" : line;
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}

	/// <summary>Creates the runner for <paramref name="name"/>.</summary>
	/// <param name="name">An agent name.</param>
	/// <returns>The runner, or null when the name is unknown.</returns>
	public static IAgentRunner? Create(string name) => name switch
	{
		"claude" => new ClaudeRunner(),
		"codex" => new CodexRunner(),
		"cursor" => new CursorRunner(),
		"gemini" => new AcpRunner("gemini", "gemini", ["--acp"]),
		"copilot" => new AcpRunner("copilot", "copilot", ["--acp"], TimeSpan.FromSeconds(5), ".github/skills"),
		"opencode" => new AcpRunner("opencode", "opencode", ["acp"]),
		_ => null,
	};
}
