using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.Codex;

/// <summary>
/// Parses <c>codex exec --json</c> output: one JSON event per line. Tool calls arrive as <c>item.*</c> events (an MCP call
/// already names its server and tool), usage on <c>turn.completed</c>, and a failure as <c>turn.failed</c> or an <c>error</c>
/// event. There is no result message: the final answer is the last <c>agent_message</c>. A server that fails to start is not in
/// the stream at all; it is a warning on stderr, which only appears with <c>RUST_LOG=codex_mcp=warn</c>.
/// </summary>
public static partial class CodexStreamParser
{
	[GeneratedRegex("MCP server startup failed server_name=\"(?<name>[^\"]+)\"")]
	private static partial Regex StartupFailure();

	private static readonly HashSet<string> NotToolCalls = ["agent_message", "error", "reasoning", "todo_list"];

	/// <summary>Parses a run's output into a transcript.</summary>
	/// <param name="stdout">What the agent wrote to standard output.</param>
	/// <param name="exitCode">The agent's exit code.</param>
	/// <param name="stderr">What the agent wrote to standard error.</param>
	/// <param name="model">
	/// The model the run asked for. Codex does not report one in its stream and reports no cost, so the cost is estimated from
	/// <see cref="ModelPrices"/> when the model is named and priced, and is absent otherwise.
	/// </param>
	/// <param name="wallClock">How long the run took as silk measured it, since Codex reports no duration. Null when not measured.</param>
	public static Transcript Parse(string stdout, int exitCode, string stderr, string? model = null, TimeSpan? wallClock = null)
	{
		Dictionary<string, ToolCall> calls = [];
		List<string> order = [];
		List<string> warnings = [];
		string? finalAnswer = null;
		string? failure = null;
		var completed = false;
		long input = 0, cached = 0, output = 0;
		double? estimate = null;
		string? threadId = null;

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

			var type = Str(node?["type"]);
			switch (type)
			{
				case "thread.started":
					threadId ??= Str(node?["thread_id"]);
					break;
				case "item.started" or "item.completed":
					if (node?["item"] is JsonObject item)
						ReadItem(item, type == "item.completed", calls, order, warnings, ref finalAnswer);
					break;
				case "turn.completed":
					completed = true;
					var usage = node?["usage"];
					var total = (long)(Num(usage?["input_tokens"]) ?? 0);
					var cache = (long)(Num(usage?["cached_input_tokens"]) ?? 0);
					input += total - cache; // Codex counts cached tokens inside input_tokens; Claude does not
					cached += cache;
					var produced = (long)(Num(usage?["output_tokens"]) ?? 0);
					output += produced;
					if (ModelPrices.Estimate(model, total - cache, cache, produced) is { } dollars)
						estimate = (estimate ?? 0) + dollars;
					break;
				case "turn.failed":
					failure = Str(node?["error"]?["message"]) ?? "turn failed";
					break;
				case "error":
					failure ??= Str(node?["message"]) ?? "error";
					break;
			}
		}

		var mcpErrors = StartupFailure().Matches(stderr).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal).ToList();
		var toolCalls = order.Select(id => calls[id]).ToList();
		if (failure is null && !completed)
			failure =
				$"no turn.completed event found in the output (exit {exitCode}); the stream may not be what this parser expects - see the raw output.\nstderr: {Trim(stderr)}";

		// A model round trip ends in a tool call or in the answer, so the turns are the tool calls plus the closing answer. Codex
		// reports no turn count; this is an estimate of one, by a rule that does not need the stream to name its model calls.
		var turns = toolCalls.Count + 1;
		var usageResult = completed
			? new Usage(input, output, cached, estimate, turns, wallClock, estimate is null ? null : model, estimate is not null)
			: null;
		return new Transcript(stdout, toolCalls, finalAnswer, failure is not null, failure, usageResult, mcpErrors, warnings, SessionId: threadId);
	}

	private static void ReadItem(
		JsonObject item,
		bool isCompleted,
		Dictionary<string, ToolCall> calls,
		List<string> order,
		List<string> warnings,
		ref string? finalAnswer
	)
	{
		var type = Str(item["type"]);
		if (type == "agent_message")
		{
			if (isCompleted && Str(item["text"]) is { } text)
				finalAnswer = text;
			return;
		}

		if (type == "error")
		{
			if (isCompleted && Str(item["message"]) is { } message)
				warnings.Add(message);
			return;
		}

		if (type is null || NotToolCalls.Contains(type) || Str(item["id"]) is not { } id)
			return;

		var status = Str(item["status"]);
		var call = type switch
		{
			"mcp_tool_call" =>
				new ToolCall(
					id,
					Str(item["server"]),
					Str(item["tool"]) ?? "(unnamed)",
					item["arguments"]?.DeepClone(),
					McpResult(item),
					isCompleted ? status != "completed" || item["error"] is JsonObject : null
				),
			"command_execution" =>
				new ToolCall(
					id,
					null,
					type,
					new JsonObject { ["command"] = Str(item["command"]) },
					Str(item["aggregated_output"]),
					isCompleted ? status != "completed" : null
				),
			_ => new ToolCall(id, null, type, Without(item, "id", "type", "status"), null, isCompleted ? status != "completed" : null),
		};
		if (!calls.ContainsKey(id))
			order.Add(id);
		calls[id] = call;
	}

	/// <summary>
	/// An MCP result as the stream reports it, as JSON with the null properties left out, because that is what the agent saw:
	/// an agent that quotes its tool result quotes this, not a text extracted from it. A failed call is its error message.
	/// </summary>
	private static string? McpResult(JsonObject item)
	{
		if (item["error"] is JsonObject error)
			return Str(error["message"]);
		if (item["result"] is not JsonObject result)
			return null;
		var copy = new JsonObject();
		foreach (var (key, value) in result)
		{
			if (value is not null)
				copy[key] = value.DeepClone();
		}

		return copy.ToJsonString();
	}

	private static JsonObject Without(JsonObject source, params string[] keys)
	{
		var copy = new JsonObject();
		foreach (var (key, value) in source)
		{
			if (!keys.Contains(key))
				copy[key] = value?.DeepClone();
		}

		return copy;
	}

	private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

	private static double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

	private static string Trim(string s) => s.Length <= 500 ? s : s[..500] + "…";
}
