using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents;

/// <summary>The agents silk knows how to drive, by the name a command line uses.</summary>
public static class AgentRegistry
{
	/// <summary>The names of the available agents.</summary>
	public static IReadOnlyList<string> Names { get; } = ["claude"];

	/// <summary>Creates the runner for <paramref name="name"/>.</summary>
	/// <param name="name">An agent name.</param>
	/// <returns>The runner, or null when the name is unknown.</returns>
	public static IAgentRunner? Create(string name) => name switch
	{
		"claude" => new ClaudeRunner(),
		_ => null,
	};
}
