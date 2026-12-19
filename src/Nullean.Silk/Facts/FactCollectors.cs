using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Scoring;

namespace Nullean.Silk.Facts;

/// <summary>Reads the facts silk keeps from what it can see without running an agent: a server's tools, a skill's folder, a freshness result.</summary>
public static class FactCollectors
{
	/// <summary>The facts of a server: its tool list, and per tool the description (prose), the schema and annotations (exact) and the size.</summary>
	/// <param name="surface">What the server listed.</param>
	public static FactSet FromSurface(ServerSurface surface)
	{
		List<Fact> facts =
		[
			new("tools", FactType.Exact, string.Join(", ", surface.Tools.Select(t => t.Name).Order(StringComparer.Ordinal))),
			new("definition-tokens", FactType.Number, surface.EstimatedTokens.ToString(CultureInfo.InvariantCulture)),
		];
		foreach (var tool in surface.Tools)
		{
			facts.Add(new Fact($"tool.{tool.Name}.description", FactType.Prose, tool.Description ?? ""));
			facts.Add(new Fact($"tool.{tool.Name}.schema", FactType.Exact, Canonical(tool.InputSchema)));
			facts.Add(new Fact($"tool.{tool.Name}.annotations", FactType.Exact, Canonical(tool.Annotations)));
			facts.Add(new Fact($"tool.{tool.Name}.tokens", FactType.Number, tool.EstimatedTokens.ToString(CultureInfo.InvariantCulture)));
		}

		return new FactSet(FactKinds.Surface, surface.Server, Sort(facts));
	}

	/// <summary>The facts of a skill: its name and description from the frontmatter, the files in its folder, and its length and the tokens its name and description cost an agent.</summary>
	/// <param name="folder">The skill's folder, holding SKILL.md.</param>
	public static FactSet FromSkill(string folder)
	{
		var root = Path.GetFullPath(folder);
		var text = File.ReadAllText(Path.Combine(root, "SKILL.md"));
		var (name, description) = SkillFootprint.ReadHeader(text);
		var files = Directory
			.EnumerateFiles(root, "*", SearchOption.AllDirectories)
			.Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
			.Where(f => !f.StartsWith(".git/", StringComparison.Ordinal))
			.Order(StringComparer.Ordinal);
		return new FactSet(
			FactKinds.Skill,
			name.Length > 0 ? name : new DirectoryInfo(root).Name,
			Sort([
				new Fact("name", FactType.Exact, name),
				new Fact("description", FactType.Prose, description),
				new Fact("files", FactType.Exact, string.Join(", ", files)),
				new Fact("lines", FactType.Number, text.Split('\n').Length.ToString(CultureInfo.InvariantCulture)),
				new Fact("footprint-tokens", FactType.Number, SkillFootprint.EstimateTokens([root]).ToString(CultureInfo.InvariantCulture)),
			])
		);
	}

	/// <summary>The facts of a freshness result (<c>freshness.json</c>): per claim, the claim's text and the verdict the documentation gave it.</summary>
	/// <param name="freshness">The parsed <c>freshness.json</c>.</param>
	/// <exception cref="FormatException">It is not a freshness result.</exception>
	public static FactSet FromFreshness(JsonNode freshness)
	{
		var skill = freshness["skill"]?.GetValue<string>() ?? throw new FormatException("a freshness result names its skill.");
		var findings = freshness["findings"] as JsonArray ?? throw new FormatException("a freshness result lists its findings.");
		List<Fact> facts = [];
		foreach (var f in findings.OfType<JsonObject>())
		{
			var claim = f["claim"]?.GetValue<string>() ?? throw new FormatException("a finding names its claim.");
			var verdict = f["verdict"]?.GetValue<string>() ?? throw new FormatException("a finding has a verdict.");
			var id = ClaimId(claim);
			facts.Add(new Fact($"claim.{id}", FactType.Exact, verdict));
			facts.Add(new Fact($"claim.{id}.text", FactType.Exact, claim));
		}

		return new FactSet(FactKinds.Evidence, skill, Sort(facts));
	}

	/// <summary>A short stable identity for a claim: the first eight hex digits of the SHA-256 of its text with whitespace folded.</summary>
	/// <param name="claim">The claim.</param>
	public static string ClaimId(string claim) =>
		Convert.ToHexString(
			SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(' ', claim.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))))
		).ToLowerInvariant()[..8];

	/// <summary>JSON with object keys in order and no spaces, so equal schemas are equal text. Empty for null.</summary>
	/// <param name="node">The JSON.</param>
	public static string Canonical(JsonNode? node)
	{
		var sb = new StringBuilder();
		Write(node, sb);
		return sb.ToString();
	}

	private static void Write(JsonNode? node, StringBuilder sb)
	{
		switch (node)
		{
			case null:
				break;
			case JsonObject o:
				sb.Append('{');
				var first = true;
				foreach (var (k, v) in o.OrderBy(p => p.Key, StringComparer.Ordinal))
				{
					if (!first)
						sb.Append(',');
					first = false;
					sb.Append(FactJson.Quote(k)).Append(':');
					if (v is null)
						sb.Append("null");
					else
						Write(v, sb);
				}

				sb.Append('}');
				break;
			case JsonArray a:
				sb.Append('[');
				for (var i = 0; i < a.Count; i++)
				{
					if (i > 0)
						sb.Append(',');
					if (a[i] is null)
						sb.Append("null");
					else
						Write(a[i], sb);
				}

				sb.Append(']');
				break;
			default:
				sb.Append(node.ToJsonString());
				break;
		}
	}

	private static List<Fact> Sort(IEnumerable<Fact> facts) => [.. facts.OrderBy(f => f.Key, StringComparer.Ordinal)];
}
