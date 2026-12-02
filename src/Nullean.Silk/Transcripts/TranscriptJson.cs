using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Silk.Transcripts;

/// <summary>
/// A transcript as JSON, so a saved run can be graded again without the agent's own parser, whichever agent produced it. Written
/// by hand over <see cref="JsonNode"/> so it stays AOT-clean.
/// </summary>
public static class TranscriptJson
{
	/// <summary>Serializes <paramref name="transcript"/>.</summary>
	/// <param name="transcript">The transcript.</param>
	public static JsonObject ToJson(Transcript transcript) =>
		new()
		{
			["rawOutput"] = transcript.RawOutput,
			["toolCalls"] = new JsonArray([
				.. transcript.ToolCalls.Select(
					c =>
						(JsonNode)new JsonObject
						{
							["id"] = c.Id,
							["server"] = c.Server,
							["name"] = c.Name,
							["input"] = c.Input?.DeepClone(),
							["result"] = c.Result,
							["isError"] = c.IsError,
						}
				)
			]),
			["finalAnswer"] = transcript.FinalAnswer,
			["runFailed"] = transcript.RunFailed,
			["failureReason"] = transcript.FailureReason,
			["usage"] = transcript.Usage is { } u
				? new JsonObject
				{
					["inputTokens"] = u.InputTokens,
					["outputTokens"] = u.OutputTokens,
					["cachedTokens"] = u.CachedTokens,
					["costUsd"] = u.CostUsd,
					["turns"] = u.Turns,
					["durationMs"] = u.Duration?.TotalMilliseconds,
				}
				: null,
			["mcpErrors"] = Strings(transcript.McpErrors),
			["warnings"] = Strings(transcript.Warnings),
		};

	/// <summary>Reads a transcript written by <see cref="ToJson"/>.</summary>
	/// <param name="json">The JSON.</param>
	/// <exception cref="FormatException">The JSON is not a transcript.</exception>
	public static Transcript FromJson(JsonNode? json)
	{
		if (json is not JsonObject root)
			throw new FormatException("a transcript must be a JSON object.");
		try
		{
			var calls = (root["toolCalls"] as JsonArray ?? [])
				.Select(n => n as JsonObject ?? throw new FormatException("a tool call must be an object."))
				.Select(
					o => new ToolCall(
						o["id"]!.GetValue<string>(),
						o["server"]?.GetValue<string>(),
						o["name"]!.GetValue<string>(),
						o["input"]?.DeepClone(),
						o["result"]?.GetValue<string>(),
						o["isError"]?.GetValue<bool>()
					)
				)
				.ToList();
			Usage? usage = root["usage"] is JsonObject u
				? new Usage(
					u["inputTokens"]?.GetValue<long>(),
					u["outputTokens"]?.GetValue<long>(),
					u["cachedTokens"]?.GetValue<long>(),
					u["costUsd"]?.GetValue<double>(),
					u["turns"]?.GetValue<int>(),
					u["durationMs"]?.GetValue<double>() is { } ms ? TimeSpan.FromMilliseconds(ms) : null
				)
				: null;
			return new Transcript(
				root["rawOutput"]?.GetValue<string>() ?? "",
				calls,
				root["finalAnswer"]?.GetValue<string>(),
				root["runFailed"]?.GetValue<bool>() ?? false,
				root["failureReason"]?.GetValue<string>(),
				usage,
				ReadStrings(root["mcpErrors"]),
				ReadStrings(root["warnings"])
			);
		}
		catch (Exception e) when (e is InvalidOperationException or NullReferenceException or JsonException)
		{
			throw new FormatException("not a transcript: " + e.Message, e);
		}
	}

	private static JsonArray? Strings(IReadOnlyList<string>? list) => list is null ? null : [.. list.Select(s => (JsonNode?)JsonValue.Create(s))];

	private static List<string>? ReadStrings(JsonNode? node) => node is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : null;
}
