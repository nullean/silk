using System.Text.Json.Nodes;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Checking;

/// <summary>
/// Which skills an agent activated, read from its transcript. Agents differ: Claude Code has a <c>Skill</c> tool whose input
/// names the skill, and Copilot reports a "Using skill: name" call; Codex and Cursor have none, so the agent loads a skill by reading its <c>SKILL.md</c> (a shell
/// <c>cat</c> for Codex, a file read for Cursor). Both are recognised, and the second only for skills the suite gave the agent,
/// since a read of any other <c>SKILL.md</c> says nothing about them.
/// </summary>
public static class SkillActivation
{
	private const string CopilotTitle = "Using skill:";

	/// <summary>The distinct skills activated, in the order they first were.</summary>
	/// <param name="transcript">What the agent did.</param>
	/// <param name="known">The skill names the suite gave the agent.</param>
	public static IReadOnlyList<string> Detect(Transcript transcript, IReadOnlyCollection<string> known)
	{
		List<string> found = [];
		foreach (var call in transcript.ToolCalls)
		{
			// Claude's tool is "Skill"; Copilot (over ACP) titles its call "Using skill: <name>" and passes {skill: name}
			var copilot = call.Name.StartsWith(CopilotTitle, StringComparison.OrdinalIgnoreCase);
			if (call.Server is null && (copilot || string.Equals(call.Name, "Skill", StringComparison.OrdinalIgnoreCase)))
			{
				var name = Text(call.Input, "skill") ?? Text(call.Input, "command") ?? Text(call.Input, "name") ??
					(copilot ? call.Name[CopilotTitle.Length..].Trim() : null);
				if (name is not null)
					Add(found, name.TrimStart('/').Trim());
				continue;
			}

			if (call.Input is null)
				continue;
			var input = call.Input.ToJsonString();
			foreach (var name in known)
			{
				if (input.Contains(name + "/SKILL.md", StringComparison.Ordinal))
					Add(found, name);
			}
		}

		return found;
	}

	private static void Add(List<string> found, string name)
	{
		if (name.Length > 0 && !found.Contains(name, StringComparer.Ordinal))
			found.Add(name);
	}

	private static string? Text(JsonNode? input, string key) => input is JsonObject o && o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
