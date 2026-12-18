using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nullean.Silk.Inspecting;

namespace Nullean.Silk.Linting;

/// <summary>
/// Checks what an MCP server says about its tools with no agent: names, duplicates, descriptions, annotations, the shape of each input
/// schema and the size of the whole list. The rules and where each comes from are in <see cref="LintRules.Server"/>.
/// </summary>
public static partial class ServerLint
{
	/// <summary>MCP's own limit on a tool name's length.</summary>
	public const int MaxName = 128;

	/// <summary>The length some model APIs allow a tool name.</summary>
	public const int PortableName = 64;

	[GeneratedRegex(@"^[A-Za-z0-9_.\-]+$")]
	private static partial Regex McpName();

	private static readonly HashSet<string> JsonTypes = ["string", "number", "integer", "boolean", "object", "array", "null"];

	/// <summary>Lints a server's tool list.</summary>
	/// <param name="surface">What the server listed.</param>
	/// <param name="declaredIn">The file that declares the server (a suite file), for locations, or null.</param>
	/// <param name="declaredLine">The line in <paramref name="declaredIn"/> that declares it.</param>
	/// <param name="maxDefinitionTokens">The most estimated tokens the definitions may take together, or null for no limit.</param>
	public static LintSubject Check(ServerSurface surface, string? declaredIn, int declaredLine, int? maxDefinitionTokens)
	{
		List<LintFinding> findings = [];

		LintFinding Find(string rule, LintSeverity severity, string tool, string message) =>
			new(rule, severity, tool.Length == 0 ? $"server {surface.Server}" : $"server {surface.Server}, tool {tool}", message, declaredIn, declaredLine);

		if (surface.Tools.Count == 0)
			findings.Add(Find("server/no-tools", LintSeverity.Warning, "", "the server lists no tools."));
		if (maxDefinitionTokens is { } limit && surface.EstimatedTokens > limit)
			findings.Add(
				Find(
					"server/definition-size",
					LintSeverity.Error,
					"",
					$"the tool definitions take about {surface.EstimatedTokens} tokens together; the limit is {limit}."
				)
			);

		foreach (var group in surface.Tools.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Key.Length > 0 && g.Count() > 1))
			findings.Add(Find("tool/duplicate-name", LintSeverity.Error, group.Key, $"{group.Count()} tools are named '{group.Key}'."));

		foreach (var tool in surface.Tools)
		{
			var name = tool.Name;
			if (name.Length == 0)
			{
				findings.Add(Find("tool/name-missing", LintSeverity.Error, "(unnamed)", "a tool has no name."));
				continue;
			}

			if (name.Length > MaxName || !McpName().IsMatch(name))
				findings.Add(
					Find(
						"tool/name-invalid",
						LintSeverity.Error,
						name,
						$"the name uses characters or a length outside MCP's: 1 to {MaxName} characters of letters, digits, underscore, hyphen and dot."
					)
				);
			else if (name.Length > PortableName || name.Contains('.', StringComparison.Ordinal))
				findings.Add(
					Find(
						"tool/name-portable",
						LintSeverity.Warning,
						name,
						$"some agents accept only letters, digits, underscore and hyphen, up to {PortableName} characters, for a tool name."
					)
				);

			if (string.IsNullOrWhiteSpace(tool.Description))
				findings.Add(Find("tool/description-missing", LintSeverity.Warning, name, "the tool has no description."));

			var annotations = tool.Annotations;
			if (annotations is null || (!annotations.ContainsKey("readOnlyHint") && !annotations.ContainsKey("destructiveHint")))
				findings.Add(Find("tool/annotations-missing", LintSeverity.Warning, name, "the tool sets neither readOnlyHint nor destructiveHint."));

			CheckSchema(tool, Find, findings);
		}

		return new LintSubject("server", surface.Server, declaredIn, findings, surface.Tools.Count, surface.EstimatedTokens);
	}

	private static void CheckSchema(ToolDefinition tool, Func<string, LintSeverity, string, string, LintFinding> find, List<LintFinding> findings)
	{
		void Bad(string message) => findings.Add(find("tool/schema-invalid", LintSeverity.Error, tool.Name, message));

		if (tool.InputSchema is null)
		{
			findings.Add(find("tool/schema-missing", LintSeverity.Error, tool.Name, "the tool has no inputSchema."));
			return;
		}

		if (tool.InputSchema is not JsonObject schema)
		{
			Bad("the inputSchema is not an object.");
			return;
		}

		if (!(schema["type"] is JsonValue t && t.TryGetValue<string>(out var type) && type == "object"))
			Bad("the inputSchema's type must be \"object\".");
		JsonObject? properties = null;
		if (schema["properties"] is { } p)
		{
			properties = p as JsonObject;
			if (properties is null)
				Bad("properties must be an object.");
		}

		if (schema["required"] is { } r)
		{
			if (r is not JsonArray required || required.Any(x => !(x is JsonValue v && v.TryGetValue<string>(out _))))
				Bad("required must be a list of property names.");
			else if (properties is not null)
			{
				foreach (var missing in required.Select(x => x!.GetValue<string>()).Where(n => !properties.ContainsKey(n)))
					Bad($"required names '{missing}', which is not in properties.");
			}
		}

		if (properties is null)
			return;
		foreach (var (key, value) in properties)
		{
			if (value is not JsonObject property)
			{
				if (value is not JsonValue { } flag || !flag.TryGetValue<bool>(out _))
					Bad($"property '{key}' is not a schema.");
				continue;
			}

			foreach (var declared in TypesOf(property["type"]))
				if (!JsonTypes.Contains(declared))
					Bad($"property '{key}' has the unknown type '{declared}'.");
			if (
				property["description"] is null && property["$ref"] is null && property["anyOf"] is null && property["oneOf"] is null &&
				property["allOf"] is null
			)
				findings.Add(find("tool/property-undescribed", LintSeverity.Note, tool.Name, $"property '{key}' has no description."));
		}
	}

	private static IEnumerable<string> TypesOf(JsonNode? node) => node switch
	{
		JsonValue v when v.TryGetValue<string>(out var s) => [s],
		JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : "(not a string)"),
		_ => [],
	};
}
