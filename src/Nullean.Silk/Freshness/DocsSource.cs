using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Silk.Freshness;

/// <summary>Where <c>silk freshness --docs-source</c> reads the documentation from: an OpenAPI document, or a JSON search endpoint.</summary>
public abstract record DocsSource
{
	/// <summary>A name to show.</summary>
	public abstract string Name { get; }

	/// <summary>
	/// Reads a source file. A JSON file with <c>openapi</c> (or <c>swagger</c>) at the top is an OpenAPI document; one with <c>search_url</c> is a
	/// search endpoint: <c>{"name": "MDN", "search_url": "https://host/api/search?q={query}", "headers": {"Authorization": "Bearer env:TOKEN"}, "max_chars": 20000}</c>.
	/// </summary>
	/// <param name="json">The file's text.</param>
	/// <exception cref="FormatException">The file is neither.</exception>
	public static DocsSource Parse(string json)
	{
		JsonObject root;
		try
		{
			root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("the documentation source is not a JSON object.");
		}
		catch (JsonException e)
		{
			throw new FormatException(
				$"the documentation source is not JSON ({e.Message}); an OpenAPI document must be JSON too: convert a YAML one first.",
				e
			);
		}

		if (root["openapi"] is not null || root["swagger"] is not null)
		{
			if (root["paths"] is not JsonObject)
				throw new FormatException("the OpenAPI document has no paths.");
			return new OpenApiSource(root);
		}

		if (root["search_url"] is JsonValue url && url.TryGetValue<string>(out var template))
		{
			if (!template.Contains("{query}", StringComparison.Ordinal))
				throw new FormatException("search_url must hold {query}, where the search text goes.");
			if (
				!Uri.TryCreate(template.Replace("{query}", "x", StringComparison.Ordinal), UriKind.Absolute, out var uri) ||
				uri.Scheme is not ("http" or "https")
			)
				throw new FormatException("search_url is not an http or https URL.");
			Dictionary<string, string> headers = [];
			if (root["headers"] is JsonObject h)
			{
				foreach (var (key, value) in h)
					headers[key] = value is JsonValue v && v.TryGetValue<string>(out var text)
						? text
						: throw new FormatException($"header '{key}' must be a string.");
			}

			var max = root["max_chars"] is JsonValue m && m.TryGetValue<int>(out var chars) ? chars : 20_000;
			if (max < 1000)
				throw new FormatException("max_chars must be at least 1000.");
			return new SearchSource(root["name"] is JsonValue n && n.TryGetValue<string>(out var name) ? name : uri.Host, template, headers, max);
		}

		throw new FormatException(
			"the documentation source is neither an OpenAPI document (it has no 'openapi' key) nor a search endpoint (it has no 'search_url')."
		);
	}
}

/// <summary>A JSON search endpoint: the tool GETs <paramref name="UrlTemplate"/> with the query in place of <c>{query}</c> and returns the body.</summary>
/// <param name="SourceName">A name to show.</param>
/// <param name="UrlTemplate">The URL, with <c>{query}</c> where the search text goes.</param>
/// <param name="Headers">Request headers; a value may hold <c>env:NAME</c> references, resolved when the server runs, so a secret is never in the file.</param>
/// <param name="MaxChars">The most characters of a response to return; a longer one is cut and says so.</param>
public sealed record SearchSource(string SourceName, string UrlTemplate, IReadOnlyDictionary<string, string> Headers, int MaxChars) : DocsSource
{
	/// <inheritdoc />
	public override string Name => SourceName;

	/// <summary>The request URL for a query.</summary>
	/// <param name="query">The search text.</param>
	public Uri UrlFor(string query) => new(UrlTemplate.Replace("{query}", Uri.EscapeDataString(query), StringComparison.Ordinal));

	/// <summary>A response as the tool returns it: the body, cut at <see cref="MaxChars"/> with a note.</summary>
	/// <param name="body">The response body.</param>
	public string Limit(string body) => body.Length <= MaxChars ? body : body[..MaxChars] + $"\n[cut: {body.Length - MaxChars} more characters]";
}

/// <summary>An OpenAPI document: operations can be searched and read, and what is read is the document's own text.</summary>
public sealed record OpenApiSource : DocsSource
{
	private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

	private readonly JsonObject _document;

	/// <summary>Wraps a parsed document.</summary>
	/// <param name="document">The OpenAPI document.</param>
	public OpenApiSource(JsonObject document)
	{
		_document = document;
		Operations = [.. ReadOperations(document)];
	}

	/// <inheritdoc />
	public override string Name => (_document["info"]?["title"] as JsonValue)?.TryGetValue<string>(out var title) == true ? title : "OpenAPI document";

	/// <summary>Every operation of the document.</summary>
	public IReadOnlyList<OpenApiOperation> Operations { get; }

	/// <summary>The operations whose id, path, summary, description or tags hold every word of the query, best first; at most ten.</summary>
	/// <param name="query">The search text.</param>
	public string Search(string query)
	{
		var words = query
			.Split([' ', '\t', '/', '-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Select(w => w.ToLowerInvariant())
			.ToArray();
		if (words.Length == 0)
			return "give some words to search for.";
		var hits = Operations
			.Select(o => (Operation: o, Score: Score(o, words)))
			.Where(h => h.Score > 0)
			.OrderByDescending(h => h.Score)
			.ThenBy(h => h.Operation.Path, StringComparer.Ordinal)
			.Take(10)
			.ToList();
		if (hits.Count == 0)
			return $"no operation of {Name} matches '{query}'.";
		return string.Join(
			'\n',
			hits.Select(
				h =>
					$"{h.Operation.Method.ToUpperInvariant()} {h.Operation.Path}{(h.Operation.Id is null ? "" : $" ({h.Operation.Id})")}: {h.Operation.Summary}"
			)
		);
	}

	/// <summary>One operation as text, by its operationId or by <c>METHOD /path</c>; null when there is none.</summary>
	/// <param name="operation">The operationId, or the method and path.</param>
	public string? Describe(string operation)
	{
		var wanted = operation.Trim();
		var found = Operations.FirstOrDefault(o => string.Equals(o.Id, wanted, StringComparison.Ordinal)) ?? Operations.FirstOrDefault(
			o => string.Equals($"{o.Method} {o.Path}", wanted, StringComparison.OrdinalIgnoreCase)
		);
		if (found is null)
			return null;
		var sb = new StringBuilder();
		sb.AppendLine(CultureInfo.InvariantCulture, $"{found.Method.ToUpperInvariant()} {found.Path}");
		if (found.Id is not null)
			sb.AppendLine(CultureInfo.InvariantCulture, $"operationId: {found.Id}");
		if (found.Summary.Length > 0)
			sb.AppendLine(CultureInfo.InvariantCulture, $"summary: {found.Summary}");
		if (found.Description is { Length: > 0 } description)
			sb.AppendLine(CultureInfo.InvariantCulture, $"description: {description}");
		var node = found.Node;
		if (node["parameters"] is JsonArray parameters)
		{
			foreach (var p in parameters.OfType<JsonObject>().Select(Resolve).OfType<JsonObject>())
				sb.AppendLine(
					CultureInfo.InvariantCulture,
					$"parameter {Text(p["name"])} (in {Text(p["in"])}{(p["required"]?.GetValue<bool>() == true ? ", required" : "")}): {Text(p["description"])}{SchemaText(p["schema"])}"
				);
		}

		if (Resolve(node["requestBody"] as JsonObject) is { } body)
		{
			sb.AppendLine(CultureInfo.InvariantCulture, $"request body: {Text(body["description"])}");
			foreach (var (type, media) in body["content"] as JsonObject ?? [])
				sb.AppendLine(CultureInfo.InvariantCulture, $"  {type}: {SchemaText((media as JsonObject)?["schema"])}");
		}

		foreach (var (code, response) in node["responses"] as JsonObject ?? [])
			sb.AppendLine(CultureInfo.InvariantCulture, $"response {code}: {Text(Resolve(response as JsonObject)?["description"])}");
		return sb.ToString().TrimEnd();
	}

	private static int Score(OpenApiOperation o, string[] words)
	{
		var id = (o.Id ?? "").ToLowerInvariant();
		var path = o.Path.ToLowerInvariant();
		var text = string.Join(' ', o.Summary, o.Description ?? "", string.Join(' ', o.Tags)).ToLowerInvariant();
		var score = 0;
		foreach (var w in words)
		{
			var s = (id.Contains(w, StringComparison.Ordinal) ? 3 : 0) + (path.Contains(w, StringComparison.Ordinal) ? 3 : 0) +
				(text.Contains(w, StringComparison.Ordinal) ? 1 : 0);
			if (s == 0)
				return 0; // every word must appear somewhere
			score += s;
		}

		return score;
	}

	private static IEnumerable<OpenApiOperation> ReadOperations(JsonObject document)
	{
		foreach (var (path, item) in document["paths"] as JsonObject ?? [])
		{
			if (item is not JsonObject pathItem)
				continue;
			foreach (var method in Methods)
			{
				if (pathItem[method] is not JsonObject op)
					continue;
				yield return new OpenApiOperation(
					method,
					path,
					Text(op["operationId"]) is { Length: > 0 } id ? id : null,
					Text(op["summary"]),
					Text(op["description"]) is { Length: > 0 } d ? d : null,
					[.. (op["tags"] as JsonArray ?? []).Select(Text)],
					op
				);
			}
		}
	}

	/// <summary>Follows a <c>$ref</c> into the document, so a parameter or body that points at a component reads as itself.</summary>
	private JsonObject? Resolve(JsonObject? node)
	{
		for (var depth = 0; node is not null && depth < 5 && node["$ref"] is JsonValue r && r.TryGetValue<string>(out var reference); depth++)
		{
			JsonNode? at = _document;
			foreach (var part in reference.TrimStart('#', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
				at = (at as JsonObject)?[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
			node = at as JsonObject;
		}

		return node;
	}

	/// <summary>A schema in one line: its type, enum, format and the names of its properties, with each property's description; references followed one level.</summary>
	private string SchemaText(JsonNode? schema, int depth = 0)
	{
		if (Resolve(schema as JsonObject) is not { } s)
			return "";
		List<string> parts = [];
		if (Text(s["type"]) is { Length: > 0 } type)
			parts.Add($"type {type}");
		if (Text(s["format"]) is { Length: > 0 } format)
			parts.Add($"format {format}");
		if (s["enum"] is JsonArray values)
			parts.Add($"one of {string.Join(", ", values.Select(Text))}");
		if (s["default"] is { } def)
			parts.Add($"default {def.ToJsonString()}");
		if (s["items"] is not null && depth < 2)
			parts.Add($"items: {SchemaText(s["items"], depth + 1).Trim()}");
		if (s["properties"] is JsonObject props && depth < 2)
		{
			var inner = props.Select(
				p =>
					$"{p.Key}{(Resolve(p.Value as JsonObject) is { } pv && Text(pv["description"]) is { Length: > 0 } pd ? $" ({pd})" : "")}{(Resolve(p.Value as JsonObject) is { } pe && pe["enum"] is JsonArray pev ? $" [{string.Join(", ", pev.Select(Text))}]" : "")}"
			);
			parts.Add("properties " + string.Join("; ", inner));
		}

		return parts.Count == 0 ? "" : " [" + string.Join(", ", parts) + "]";
	}

	private static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToJsonString().Trim('"') ?? "";
}

/// <summary>One operation of an OpenAPI document.</summary>
/// <param name="Method">The HTTP method, lower case.</param>
/// <param name="Path">The path template.</param>
/// <param name="Id">The operationId, when it has one.</param>
/// <param name="Summary">The summary; empty when there is none.</param>
/// <param name="Description">The description, when there is one.</param>
/// <param name="Tags">The tags.</param>
/// <param name="Node">The operation's JSON.</param>
public sealed record OpenApiOperation(string Method, string Path, string? Id, string Summary, string? Description, IReadOnlyList<string> Tags, JsonObject Node);
