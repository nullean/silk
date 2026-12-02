// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/StructuralCheck.cs); see DECISIONS.md.
using Nullean.Silk.Model;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Checking;

/// <summary>
/// Deterministic facts computed directly from the transcript, independent of the judge: did the agent call every tool the
/// scenario requires and none it forbids, stay inside its turn budget, and have every MCP server actually connect. A judge
/// can be wrong or lenient about nuance; these are facts.
/// </summary>
public static class StructuralCheck
{
	/// <summary>The violations of the scenario's checks. Empty means every check held.</summary>
	/// <param name="scenario">The scenario.</param>
	/// <param name="transcript">What the agent did.</param>
	public static IReadOnlyList<string> Violations(Scenario scenario, Transcript transcript)
	{
		List<string> violations = [];
		foreach (var server in transcript.McpErrors ?? [])
			violations.Add($"MCP server '{server}' did not connect");
		foreach (var check in scenario.Checks)
		{
			switch (check)
			{
				case CalledCheck c when !transcript.Called(c.Tool):
					violations.Add($"never called required tool '{c.Tool}'");
					break;
				case NotCalledCheck n when transcript.Called(n.Tool):
					violations.Add($"called forbidden tool '{n.Tool}'");
					break;
				case MaxTurnsCheck { } m:
					if (transcript.Usage?.Turns is not { } turns)
						violations.Add($"cannot check max_turns {m.Turns}: the agent did not report its turns");
					else if (turns > m.Turns)
						violations.Add($"took {turns} turns, more than the allowed {m.Turns}");
					break;
			}
		}

		return violations;
	}
}
