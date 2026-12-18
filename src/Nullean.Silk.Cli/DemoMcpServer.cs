using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Silk.Cli;

/// <summary>
/// A tiny stdio MCP server for trying silk with no credentials and no other tools: one tool, <c>shout</c>, which upper-cases its
/// text. Newline-delimited JSON-RPC on the given reader and writer. It answers only what an agent needs (<c>initialize</c>,
/// <c>tools/list</c>, <c>tools/call</c>, <c>ping</c>), ignores notifications, and refuses anything else with -32601.
/// </summary>
internal static class DemoMcpServer
{
	/// <summary>Serves until the input ends.</summary>
	/// <param name="input">Requests, one JSON object per line.</param>
	/// <param name="output">Responses, one JSON object per line.</param>
	public static void Run(TextReader input, TextWriter output)
	{
		while (input.ReadLine() is { } line)
		{
			if (string.IsNullOrWhiteSpace(line))
				continue;
			var response = Handle(line);
			if (response is not null)
			{
				output.WriteLine(response.ToJsonString());
				output.Flush();
			}
		}
	}

	/// <summary>The response to one request line, or null when none is due (a notification).</summary>
	/// <param name="line">The request.</param>
	internal static JsonObject? Handle(string line)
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
			return null; // a notification has no id and gets no answer
		var method = (request["method"] as JsonValue)?.TryGetValue<string>(out var m) == true ? m : null;
		switch (method)
		{
			case "initialize":
				var version = ((request["params"] as JsonObject)?["protocolVersion"] as JsonValue)?.TryGetValue<string>(out var v) == true ? v : "2025-06-18";
				return Result(
					id,
					new JsonObject
					{
						["protocolVersion"] = version,
						["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
						["serverInfo"] = new JsonObject { ["name"] = "silk-demo", ["version"] = "0.1.0" },
					}
				);
			case "ping":
				return Result(id, []);
			case "tools/list":
				return Result(
					id,
					new JsonObject
					{
						["tools"] = new JsonArray(new JsonObject
						{
							["name"] = "shout",
							["description"] = "Upper-case the given text.",
							["inputSchema"] = new JsonObject
							{
								["type"] = "object",
								["properties"] = new JsonObject
								{
									["text"] = new JsonObject { ["type"] = "string", ["description"] = "The text to upper-case." },
								},
								["required"] = new JsonArray((JsonNode?)"text"),
							},
							["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["destructiveHint"] = false, ["openWorldHint"] = false },
						}),
					}
				);
			case "tools/call":
				var arguments = (request["params"] as JsonObject)?["arguments"] as JsonObject;
				var name = ((request["params"] as JsonObject)?["name"] as JsonValue)?.TryGetValue<string>(out var n) == true ? n : null;
				if (name != "shout")
					return Error(id, -32602, $"unknown tool '{name}'");
				var text = (arguments?["text"] as JsonValue)?.TryGetValue<string>(out var t) == true ? t : "";
				return Result(id, new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text.ToUpperInvariant() }) });
			default:
				return Error(id, -32601, "method not found");
		}
	}

	private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

	private static JsonObject Error(JsonNode? id, int code, string message) =>
		new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
