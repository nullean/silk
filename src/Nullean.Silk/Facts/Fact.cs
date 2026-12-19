using System.Text;
using System.Text.Json;

namespace Nullean.Silk.Facts;

/// <summary>How a fact is compared with its accepted value.</summary>
public enum FactType
{
	/// <summary>Any difference counts: a name, a schema, a verdict, a list.</summary>
	Exact,

	/// <summary>A count or a size: it counts when it moves by <see cref="FactCompare.RelativeTolerance"/> and at least one.</summary>
	Number,

	/// <summary>Wording: it counts when its meaning changed, which only a judge can say.</summary>
	Prose,
}

/// <summary>One thing silk learned: a key, how to compare it, and its value as text.</summary>
/// <param name="Key">A stable name, such as <c>tool.search_docs.description</c>.</param>
/// <param name="Type">How it is compared.</param>
/// <param name="Value">The value.</param>
public sealed record Fact(string Key, FactType Type, string Value);

/// <summary>The facts of one subject (a server, a skill) of one kind.</summary>
/// <param name="Kind">The kind: <see cref="FactKinds"/>.</param>
/// <param name="Subject">What the facts are about: a server's name, a skill's name.</param>
/// <param name="Facts">The facts, in key order.</param>
public sealed record FactSet(string Kind, string Subject, IReadOnlyList<Fact> Facts)
{
	/// <summary>The identity of the set: kind and subject.</summary>
	public string Key => $"{Kind}/{Subject}";

	/// <summary>The set as a file: sorted, one fact a line, LF endings and no timestamp, so a change is a line in a diff and nothing changes by being written again.</summary>
	public string ToJson()
	{
		var sb = new StringBuilder();
		sb.Append("{\n  \"kind\": ").Append(FactJson.Quote(Kind)).Append(",\n  \"subject\": ").Append(FactJson.Quote(Subject)).Append(",\n  \"facts\": [\n");
		var ordered = Facts.OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
		for (var i = 0; i < ordered.Count; i++)
			sb
				.Append("    {\"key\": ")
				.Append(FactJson.Quote(ordered[i].Key))
				.Append(", \"type\": \"")
				.Append(ordered[i].Type.ToString().ToLowerInvariant())
				.Append("\", \"value\": ")
				.Append(FactJson.Quote(ordered[i].Value))
				.Append('}')
				.Append(i < ordered.Count - 1 ? ",\n" : "\n");
		return sb.Append("  ]\n}\n").ToString();
	}

	/// <summary>Reads a set from its file.</summary>
	/// <param name="json">The file's text.</param>
	/// <exception cref="FormatException">The text is not a facts file.</exception>
	public static FactSet FromJson(string json)
	{
		try
		{
			using var d = JsonDocument.Parse(json);
			var root = d.RootElement;
			List<Fact> facts = [];
			foreach (var f in root.GetProperty("facts").EnumerateArray())
			{
				var type = Enum.Parse<FactType>(f.GetProperty("type").GetString() ?? "", ignoreCase: true);
				facts.Add(new Fact(f.GetProperty("key").GetString()!, type, f.GetProperty("value").GetString()!));
			}

			return new FactSet(root.GetProperty("kind").GetString()!, root.GetProperty("subject").GetString()!, facts);
		}
		catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
		{
			throw new FormatException($"not a facts file ({e.GetType().Name}).", e);
		}
	}
}

/// <summary>The kinds of fact silk keeps.</summary>
public static class FactKinds
{
	/// <summary>What a server offers: its tools, descriptions, schemas and sizes.</summary>
	public const string Surface = "surface";

	/// <summary>What a skill claims: its name, description, files and size.</summary>
	public const string Skill = "skill";

	/// <summary>What the documentation said about a skill's claims: freshness verdicts.</summary>
	public const string Evidence = "evidence";
}

/// <summary>Writes JSON strings the way a person reads a diff: only what JSON requires is escaped, so a quote is <c>\"</c> and a non-ASCII letter is itself.</summary>
internal static class FactJson
{
	/// <summary>A JSON string literal for <paramref name="text"/>.</summary>
	/// <param name="text">The text.</param>
	public static string Quote(string text)
	{
		var sb = new StringBuilder(text.Length + 2).Append('"');
		foreach (var c in text)
			switch (c)
			{
				case '"':
					sb.Append("\\\"");
					break;
				case '\\':
					sb.Append("\\\\");
					break;
				case '\n':
					sb.Append("\\n");
					break;
				case '\r':
					sb.Append("\\r");
					break;
				case '\t':
					sb.Append("\\t");
					break;
				case < ' ':
					sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
					break;
				default:
					sb.Append(c);
					break;
			}

		return sb.Append('"').ToString();
	}
}
