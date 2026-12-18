using System.Text.Json;
using System.Text.Json.Nodes;
using Nullean.Silk.Freshness;
using Nullean.Silk.Running;

namespace Nullean.Silk.Cli;

/// <summary>
/// A stdio MCP server that serves a <see cref="DocsSource"/> to the agent <c>silk freshness --docs-source</c> runs, so a source that is not an MCP
/// server is read through the same tool-call path as one that is, and a quote is checked against what a tool returned, as always. An OpenAPI
/// document gets <c>search_operations</c> and <c>get_operation</c>; a search endpoint gets <c>search_docs</c>. Newline-delimited JSON-RPC.
/// </summary>
internal static class DocsMcpServer
{
	/// <summary>The name the agent knows the server by. Only its results count as evidence.</summary>
	public const string ServerName = "docs-source";

	/// <summary>Serves until the input ends.</summary>
	/// <param name="input">Requests, one JSON object per line.</param>
	/// <param name="output">Responses, one JSON object per line.</param>
	/// <param name="source">What to serve.</param>
	/// <param name="http">The client for a search endpoint.</param>
	/// <param name="environment">Reads an environment variable, for the <c>env:NAME</c> references in a search endpoint's headers.</param>
	/// <param name="cancellationToken">Cancels serving.</param>
	public static async Task RunAsync(
		TextReader input,
		TextWriter output,
		DocsSource source,
		HttpClient http,
		Func<string, string?> environment,
		CancellationToken cancellationToken
	)
	{
		while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
		{
			if (string.IsNullOrWhiteSpace(line))
				continue;
			var response = await HandleAsync(line, source, http, environment, cancellationToken).ConfigureAwait(false);
			if (response is not null)
			{
				await output.WriteLineAsync(response.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
				await output.FlushAsync(cancellationToken).ConfigureAwait(false);
			}
		}
	}

	/// <summary>The response to one request line, or null when none is due (a notification).</summary>
	/// <param name="line">The request.</param>
	/// <param name="source">What to serve.</param>
	/// <param name="http">The client for a search endpoint.</param>
	/// <param name="environment">Reads an environment variable.</param>
	/// <param name="cancellationToken">Cancels the request.</param>
	internal static async Task<JsonObject?> HandleAsync(
		string line,
		DocsSource source,
		HttpClient http,
		Func<string, string?> environment,
		CancellationToken cancellationToken
	)
	{
		JsonObject request;
		try
		{
			request = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("not an object");
		}
		catch (JsonException)
		{
			return Error(null, -32700, "parse error");
		}

		var id = request["id"]?.DeepClone();
		if (id is null)
			return null;
		var method = (request["method"] as JsonValue)?.TryGetValue<string>(out var m) == true ? m : null;
		var parameters = request["params"] as JsonObject;
		switch (method)
		{
			case "initialize":
				var version = (parameters?["protocolVersion"] as JsonValue)?.TryGetValue<string>(out var v) == true ? v : "2025-06-18";
				return Result(
					id,
					new JsonObject
					{
						["protocolVersion"] = version,
						["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
						["serverInfo"] = new JsonObject { ["name"] = "silk-docs-source", ["version"] = "0.1.0" },
					}
				);
			case "ping":
				return Result(id, []);
			case "tools/list":
				return Result(id, new JsonObject { ["tools"] = new JsonArray([.. Tools(source)]) });
			case "tools/call":
				var name = (parameters?["name"] as JsonValue)?.TryGetValue<string>(out var n) == true ? n : null;
				var arguments = parameters?["arguments"] as JsonObject;
				var (text, isError) = await CallAsync(name, arguments, source, http, environment, cancellationToken).ConfigureAwait(false);
				return Result(id, new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = isError });
			default:
				return Error(id, -32601, "method not found");
		}
	}

	private static async Task<(string Text, bool IsError)> CallAsync(
		string? tool,
		JsonObject? arguments,
		DocsSource source,
		HttpClient http,
		Func<string, string?> environment,
		CancellationToken cancellationToken
	)
	{
		string Argument(string key) => (arguments?[key] as JsonValue)?.TryGetValue<string>(out var s) == true ? s : "";

		switch (source, tool)
		{
			case (OpenApiSource api, "search_operations"):
				return (api.Search(Argument("query")), false);
			case (OpenApiSource api, "get_operation"):
				return api.Describe(Argument("operation")) is { } text
					? (text, false)
					: ($"no operation '{Argument("operation")}'; use search_operations to find one.", true);
			case (SearchSource search, "search_docs"):
				var query = Argument("query");
				if (query.Length == 0)
					return ("give some words to search for.", true);
				try
				{
					using var message = new HttpRequestMessage(HttpMethod.Get, search.UrlFor(query));
					foreach (var (key, value) in search.Headers)
						message.Headers.TryAddWithoutValidation(key, EnvRefs.Resolve(value, environment));
					using var response = await http.SendAsync(message, cancellationToken).ConfigureAwait(false);
					var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
					return response.IsSuccessStatusCode
						? (search.Limit(body), false)
						: ($"the search answered {(int)response.StatusCode} {response.ReasonPhrase}.", true);
				}
				catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
				{
					return ($"the search failed: {e.Message}", true);
				}

			default:
				return ($"unknown tool '{tool}'.", true);
		}
	}

	private static IEnumerable<JsonNode> Tools(DocsSource source)
	{
		static JsonObject Tool(string name, string description, string argument, string argumentDescription) =>
			new()
			{
				["name"] = name,
				["description"] = description,
				["inputSchema"] = new JsonObject
				{
					["type"] = "object",
					["properties"] = new JsonObject { [argument] = new JsonObject { ["type"] = "string", ["description"] = argumentDescription } },
					["required"] = new JsonArray((JsonNode?)argument),
				},
				["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["destructiveHint"] = false, ["openWorldHint"] = true },
			};

		if (source is OpenApiSource)
		{
			yield return Tool(
				"search_operations",
				$"Find operations of the {source.Name} API by words of their id, path, summary or description.",
				"query",
				"Words to search for."
			);
			yield return Tool(
				"get_operation",
				$"Read one operation of the {source.Name} API: its description, parameters, request body and responses.",
				"operation",
				"An operationId, or a method and path such as 'GET /pet/{petId}'."
			);
		}
		else
			yield return Tool("search_docs", $"Search the {source.Name} documentation; returns the search response as JSON.", "query", "Words to search for.");
	}

	private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

	private static JsonObject Error(JsonNode? id, int code, string message) =>
		new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
