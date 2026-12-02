using Nullean.Silk.Agents.Acp;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents;

/// <summary>The agents silk knows how to drive, by the name a command line uses.</summary>
public static class AgentRegistry
{
	/// <summary>The names of the available agents.</summary>
	public static IReadOnlyList<string> Names { get; } = ["claude", "codex", "cursor", "gemini", "copilot", "opencode"];

	/// <summary>Creates the runner for <paramref name="name"/>.</summary>
	/// <param name="name">An agent name.</param>
	/// <returns>The runner, or null when the name is unknown.</returns>
	public static IAgentRunner? Create(string name) => name switch
	{
		"claude" => new ClaudeRunner(),
		"codex" => new CodexRunner(),
		"cursor" => new CursorRunner(),
		"gemini" => new AcpRunner("gemini", "gemini", ["--acp"]),
		"copilot" => new AcpRunner("copilot", "copilot", ["--acp"], TimeSpan.FromSeconds(5)),
		"opencode" => new AcpRunner("opencode", "opencode", ["acp"]),
		_ => null,
	};
}
