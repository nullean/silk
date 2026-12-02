using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Silk.Importing;

/// <summary>
/// Turns a skill's <c>evals/evals.json</c> (the agentskills.io format: <c>skill_name</c> and <c>evals</c>, each with an
/// <c>id</c>, <c>prompt</c>, <c>expected_output</c>, optional <c>files</c> and optional string <c>assertions</c>) into a silk suite with a
/// with-skill and a without-skill arm. Assertions become the rubric, so the judge rules on each; <c>expected_output</c> becomes the
/// success criteria. Input files are copied into the workspace by a POSIX setup command. The format is described by examples
/// only (there is no schema), so unknown fields are ignored and a missing one is an error naming it.
/// </summary>
public static class AgentSkillsEvals
{
	/// <summary>Builds the suite YAML.</summary>
	/// <param name="evalsJson">The contents of evals.json.</param>
	/// <param name="skillPath">The skill folder as the suite will name it: relative to the suite file.</param>
	/// <exception cref="FormatException">The JSON is not an evals file.</exception>
	public static string ToSuiteYaml(string evalsJson, string skillPath)
	{
		JsonObject root;
		try
		{
			root = JsonNode.Parse(evalsJson) as JsonObject ?? throw new FormatException("evals.json must be a JSON object.");
		}
		catch (JsonException e)
		{
			throw new FormatException("evals.json is not valid JSON: " + e.Message, e);
		}

		var name = Text(root["skill_name"]) ?? throw new FormatException("evals.json has no skill_name.");
		var evals = root["evals"] as JsonArray ?? throw new FormatException("evals.json has no evals array.");
		if (evals.Count == 0)
			throw new FormatException("evals.json has no evals.");
		var skill = skillPath.Replace('\\', '/').TrimEnd('/');
		var sb = new StringBuilder();
		sb.AppendLine(
			CultureInfo.InvariantCulture,
			$"# Imported from {skill}/evals/evals.json (agentskills.io format). Each eval runs with and without the skill."
		);
		sb.AppendLine(CultureInfo.InvariantCulture, $"name: {Q(name + "-evals")}");
		sb.AppendLine("arms:");
		sb.AppendLine(CultureInfo.InvariantCulture, $"  with-skill: {{skills: [{Q(skill)}]}}");
		sb.AppendLine("  without-skill: {skills: []}");
		sb.AppendLine("scenarios:");
		HashSet<string> ids = [];
		foreach (var node in evals)
		{
			var eval = node as JsonObject ?? throw new FormatException("an eval must be an object.");
			var id = "eval-" + (Text(eval["id"]) ?? throw new FormatException("an eval has no id."));
			if (!ids.Add(id))
				throw new FormatException($"duplicate eval id '{id}'.");
			var prompt = Text(eval["prompt"]) ?? throw new FormatException($"{id} has no prompt.");
			var expected = Text(eval["expected_output"]);
			var assertions = (eval["assertions"] as JsonArray)?.Select(
				a => Text(a) ?? throw new FormatException($"{id} has an assertion that is not a string.")
			).ToList() ?? [];
			if (expected is null && assertions.Count == 0)
				throw new FormatException($"{id} has neither expected_output nor assertions to grade against.");
			sb.AppendLine(CultureInfo.InvariantCulture, $"  - id: {Q(id)}");
			sb.AppendLine(CultureInfo.InvariantCulture, $"    prompt: {Q(prompt)}");
			if (expected is not null)
				sb.AppendLine(CultureInfo.InvariantCulture, $"    success_criteria: {Q(expected)}");
			if (assertions.Count > 0)
			{
				sb.AppendLine("    rubric:");
				foreach (var a in assertions)
					sb.AppendLine(CultureInfo.InvariantCulture, $"      - {Q(a)}");
			}

			var files = (eval["files"] as JsonArray)?.Select(
				f => Text(f) ?? throw new FormatException($"{id} has a file that is not a string.")
			).ToList() ?? [];
			if (files.Count > 0)
			{
				sb.AppendLine("    setup:");
				foreach (var f in files)
				{
					var relative = f.Replace('\\', '/');
					if (relative.StartsWith('/') || relative.Split('/').Contains(".."))
						throw new FormatException($"{id}: file '{f}' must be a relative path inside the skill folder.");
					var dir = relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : ".";
					sb.AppendLine(
						CultureInfo.InvariantCulture,
						$"      - {Q($"mkdir -p \"$SILK_WORKSPACE/{dir}\" && cp -R \"{skill}/{relative}\" \"$SILK_WORKSPACE/{relative}\"")}"
					);
				}
			}
		}

		return sb.ToString();
	}

	private static string? Text(JsonNode? node) => node is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToJsonString()) : null;

	/// <summary>A JSON string, which is also a valid double-quoted YAML scalar.</summary>
	private static string Q(string s) => JsonSerializer.Serialize(s, JsonStringContext.Default.String);
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class JsonStringContext : System.Text.Json.Serialization.JsonSerializerContext;
