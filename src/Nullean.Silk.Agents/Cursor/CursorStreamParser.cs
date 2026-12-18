using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.Cursor;

/// <summary>
/// Parses <c>cursor-agent -p --output-format stream-json</c> output: one JSON event per line. A tool call is a
/// <c>tool_call</c> event (<c>started</c> then <c>completed</c>) whose <c>tool_call</c> object has one property naming the kind:
/// <c>mcpToolCall</c> (the server and tool are <c>providerIdentifier</c> and <c>toolName</c>), <c>shellToolCall</c>, and so on. Cursor
/// finds MCP tools lazily through <c>getMcpToolsToolCall</c>, a discovery call that is not a call of the tool, so it has no server.
/// A server that cannot be reached is not in the stream as such: Cursor answers the agent's lookup with "namespace X not found" and
/// its call with "MCP server does not exist: X".
/// </summary>
public static partial class CursorStreamParser
{
	[GeneratedRegex("""namespace "(?<name>[^"]+)" not found|MCP server does not exist: (?<name2>[^\s",]+)""")]
	private static partial Regex MissingServer();

	private const string Suffix = "ToolCall";

	/// <summary>Parses a run's output into a transcript.</summary>
	/// <param name="stdout">What the agent wrote to standard output.</param>
	/// <param name="exitCode">The agent's exit code.</param>
	/// <param name="stderr">What the agent wrote to standard error.</param>
	/// <param name="configuredServers">
	/// The servers the suite gave the agent. A server named in a "not found" message is only reported when it is one of these, so
	/// an agent that asks for a server it made up is not an infrastructure error. Null reports every one.
	/// </param>
	/// <param name="model">
	/// The model the run asked for. Cursor reports no cost, so it is estimated from <see cref="ModelPrices"/> when the model is named and
	/// priced; "Auto" and any model without a price give no cost. When null, the model in the init event is used.
	/// </param>
	public static Transcript Parse(string stdout, int exitCode, string stderr, IReadOnlyCollection<string>? configuredServers = null, string? model = null)
	{
		Dictionary<string, ToolCall> calls = [];
		List<string> order = [];
		List<string> mcpErrors = [];
		string? lastAssistant = null;
		string? failure = null;
		Usage? usage = null;
		var gotResult = false;
		HashSet<string> modelCalls = [with(StringComparer.Ordinal)];
		string? initModel = null;
		string? sessionId = null;

		foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			JsonNode? node;
			try
			{
				node = JsonNode.Parse(line);
			}
			catch (JsonException)
			{
				continue; // a non-JSON line (stray log output) is skipped, not fatal
			}

			sessionId ??= Str(node?["session_id"]);
			if (Str(node?["model_call_id"]) is { Length: > 0 } modelCall)
				modelCalls.Add(modelCall);
			switch (Str(node?["type"]))
			{
				case "system":
					initModel ??= Str(node?["model"]);
					break;
				case "assistant":
					if (AssistantText(node?["message"]) is { Length: > 0 } text)
						lastAssistant = text;
					break;
				case "tool_call":
					ReadToolCall(node!, calls, order, mcpErrors, configuredServers);
					break;
				case "result":
					gotResult = true;
					var flagged = node?["is_error"] is JsonValue e && e.TryGetValue<bool>(out var isError) && isError;
					var notSuccess = Str(node?["subtype"]) is { } sub && sub != "success";
					if (flagged || notSuccess)
						failure = Str(node?["result"]) is { Length: > 0 } message ? message : "the run reported an error";
					usage = ReadUsage(node, model ?? initModel, modelCalls.Count);
					break;
			}
		}

		if (!gotResult && failure is null)
			failure =
				$"no result event found in the output (exit {exitCode}); the stream may not be what this parser expects - see the raw output.\nstderr: {Trim(stderr)}";

		var toolCalls = order.Select(id => calls[id]).ToList();
		return new Transcript(
			stdout,
			toolCalls,
			lastAssistant,
			failure is not null,
			failure,
			usage,
			[.. mcpErrors.Distinct(StringComparer.Ordinal)],
			SessionId: sessionId
		);
	}

	private static void ReadToolCall(
		JsonNode node,
		Dictionary<string, ToolCall> calls,
		List<string> order,
		List<string> mcpErrors,
		IReadOnlyCollection<string>? configured
	)
	{
		if (
			Str(node["call_id"]) is not { } id || node["tool_call"] is not JsonObject wrapper ||
			wrapper.FirstOrDefault(p => p.Value is JsonObject) is not { Value: JsonObject body, Key: var key }
		)
			return;
		var isCompleted = Str(node["subtype"]) == "completed";
		var args = body["args"] as JsonObject;
		var (failed, text) = isCompleted ? ReadResult(body["result"] as JsonObject) : (null, null);
		if (text is not null && MissingServer().Match(text) is { Success: true } m)
		{
			var name = m.Groups["name"].Success ? m.Groups["name"].Value : m.Groups["name2"].Value;
			if (configured is null || configured.Contains(name))
				mcpErrors.Add(name);
		}

		ToolCall call;
		if (key == "mcpToolCall")
		{
			call = new ToolCall(
				id,
				Str(args?["providerIdentifier"]) ?? Str(args?["serverIdentifier"]),
				Str(args?["toolName"]) ?? Str(args?["name"]) ?? "(unnamed)",
				args?["args"]?.DeepClone(),
				text,
				failed
			);
		}
		else
		{
			var name = key.EndsWith(Suffix, StringComparison.Ordinal) ? key[..^Suffix.Length] : key;
			call = new ToolCall(id, null, name, Without(args, "toolCallId"), text, failed);
		}

		if (!calls.ContainsKey(id))
			order.Add(id);
		calls[id] = call;
	}

	/// <summary>The text of a tool result and whether it failed, from <c>{success: ...}</c>, <c>{failure: ...}</c> or <c>{error: ...}</c>.</summary>
	private static (bool? Failed, string? Text) ReadResult(JsonObject? result)
	{
		if (result is null)
			return (null, null);
		if (result["error"] is JsonObject error)
			return (true, Str(error["error"]) ?? error.ToJsonString());
		if (result["failure"] is JsonObject failure)
		{
			var output = Str(failure["interleavedOutput"]) ?? string.Concat(Str(failure["stdout"]), Str(failure["stderr"]));
			return (true, output.Length > 0 ? output : failure.ToJsonString());
		}

		if (result["success"] is not JsonNode success)
			return (null, result.ToJsonString());
		var isError = success is JsonObject o && o["isError"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
		return (isError, SuccessText(success));
	}

	private static string SuccessText(JsonNode success)
	{
		if (success is not JsonObject o)
			return success.ToJsonString();
		// an MCP result: content is a list of {text: {text}} parts; a shell result has interleavedOutput; a read has content text
		if (o["content"] is JsonArray parts)
		{
			var sb = new StringBuilder();
			foreach (var part in parts)
			{
				if (Str(part?["text"]?["text"]) is { } t)
					sb.Append(t);
				else if (part is not null)
					sb.Append(part.ToJsonString());
			}

			return sb.ToString();
		}

		return Str(o["content"]) ?? Str(o["interleavedOutput"]) ?? Str(o["stdout"]) ?? o.ToJsonString();
	}

	private static Usage? ReadUsage(JsonNode? result, string? model, int modelCalls)
	{
		var u = result?["usage"];
		var duration = Num(result?["duration_ms"]) is { } ms ? TimeSpan.FromMilliseconds(ms) : (TimeSpan?)null;
		if (u is null && duration is null)
			return null;
		var input = (long?)Num(u?["inputTokens"]);
		var output = (long?)Num(u?["outputTokens"]);
		var cacheRead = (long?)Num(u?["cacheReadTokens"]);
		var cacheWrite = (long?)Num(u?["cacheWriteTokens"]) ?? 0;
		double? estimate = input is null || output is null ? null : ModelPrices.Estimate(model, input.Value, cacheRead ?? 0, output.Value, cacheWrite);
		// Cursor tags each model request on its events; the distinct tags are its turns.
		return new Usage(
			input,
			output,
			cacheRead,
			estimate,
			modelCalls > 0 ? modelCalls : null,
			duration,
			estimate is null ? null : model,
			estimate is not null
		);
	}

	private static string? AssistantText(JsonNode? message)
	{
		if (message?["content"] is not JsonArray parts)
			return null;
		var text = string.Concat(parts.Select(p => Str(p?["type"]) == "text" ? Str(p?["text"]) : null));
		return text;
	}

	private static JsonObject? Without(JsonObject? source, string key)
	{
		if (source is null)
			return null;
		var copy = new JsonObject();
		foreach (var (k, value) in source)
		{
			if (k != key)
				copy[k] = value?.DeepClone();
		}

		return copy;
	}

	private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

	private static double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

	private static string Trim(string s) => s.Length <= 500 ? s : s[..500] + "…";
}
