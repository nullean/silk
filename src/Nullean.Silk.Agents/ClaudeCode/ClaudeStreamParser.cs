// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/AgentTranscript.cs); see DECISIONS.md.
using System.Text.Json;
using System.Text.Json.Nodes;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.ClaudeCode;

/// <summary>
/// Parses Claude Code's <c>--output-format stream-json --verbose</c> output: one JSON object per line. Claude Code reports an
/// MCP tool as <c>mcp__&lt;server&gt;__&lt;tool&gt;</c>; the parser splits that into the server and the bare tool name, so a
/// check never depends on a prefix the suite author has to keep in sync with the server's name.
/// </summary>
public static class ClaudeStreamParser
{
	private const string McpPrefix = "mcp__";

	/// <summary>Parses a run's output into a transcript.</summary>
	/// <param name="stdout">What the agent wrote to standard output.</param>
	/// <param name="exitCode">The agent's exit code.</param>
	/// <param name="stderr">What the agent wrote to standard error.</param>
	public static Transcript Parse(string stdout, int exitCode, string stderr)
	{
		Dictionary<string, ToolCall> toolCallsById = [];
		List<string> order = [];
		List<string> mcpErrors = [];
		string? finalAnswer = null;
		var sawResult = false;
		var resultIsError = false;
		Usage? usage = null;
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

			var type = Str(node?["type"]);
			sessionId = Str(node?["session_id"]) ?? sessionId;
			if (type == "system" && Str(node?["subtype"]) == "init" && node?["mcp_servers"] is JsonArray servers)
			{
				foreach (var server in servers)
				{
					if (Str(server?["status"]) is { } status && status != "connected")
						mcpErrors.Add(Str(server?["name"]) ?? "(unnamed)");
				}

				continue;
			}

			if (type == "result")
			{
				sawResult = true;
				finalAnswer = Str(node?["result"]);
				resultIsError = node?["is_error"] is JsonValue e && e.TryGetValue<bool>(out var isError) && isError;
				usage = ReadUsage(node);
				continue;
			}

			if (type is not ("assistant" or "user") || node?["message"]?["content"] is not JsonArray blocks)
				continue;

			foreach (var block in blocks)
			{
				var blockType = Str(block?["type"]);
				if (blockType == "tool_use" && Str(block?["id"]) is { } id && Str(block?["name"]) is { } name)
				{
					var (server, tool) = SplitName(name);
					toolCallsById[id] = new ToolCall(id, server, tool, block?["input"]?.DeepClone(), null, null);
					order.Add(id);
				}
				else if (blockType == "tool_result" && Str(block?["tool_use_id"]) is { } toolUseId && toolCallsById.TryGetValue(toolUseId, out var call))
				{
					var isError = block?["is_error"] is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;
					toolCallsById[toolUseId] = call with { Result = ReadResult(block?["content"]), IsError = isError };
				}
			}
		}

		var toolCalls = order.Select(id => toolCallsById[id]).ToList();
		if (!sawResult)
		{
			return new Transcript(
				stdout,
				toolCalls,
				null,
				RunFailed: true,
				$"no 'result' message found in stream-json output (exit {exitCode}); the envelope may not match what this parser expects - see stderr and the raw output.\nstderr: {Trim(stderr)}",
				null,
				mcpErrors,
				SessionId: sessionId
			);
		}

		return new Transcript(
			stdout,
			toolCalls,
			finalAnswer,
			RunFailed: resultIsError,
			resultIsError ? $"result reported is_error (exit {exitCode})" : null,
			usage,
			mcpErrors,
			SessionId: sessionId
		);
	}

	/// <summary>Splits <c>mcp__server__tool</c> into its server and tool. Any other name is a built-in tool with no server.</summary>
	/// <param name="name">The tool name as Claude Code reports it.</param>
	internal static (string? Server, string Tool) SplitName(string name)
	{
		if (!name.StartsWith(McpPrefix, StringComparison.Ordinal))
			return (null, name);
		var rest = name[McpPrefix.Length..];
		var separator = rest.IndexOf("__", StringComparison.Ordinal);
		return separator <= 0 || separator + 2 >= rest.Length ? (null, name) : (rest[..separator], rest[(separator + 2)..]);
	}

	private static Usage? ReadUsage(JsonNode? result)
	{
		var usage = result?["usage"];
		var cost = Num(result?["total_cost_usd"]);
		var turns = Num(result?["num_turns"]);
		var duration = Num(result?["duration_ms"]);
		var input = Num(usage?["input_tokens"]);
		var output = Num(usage?["output_tokens"]);
		var cached = Num(usage?["cache_read_input_tokens"]);
		if (cost is null && turns is null && duration is null && input is null && output is null && cached is null)
			return null;
		return new Usage((long?)input, (long?)output, (long?)cached, cost, (int?)turns, duration is null ? null : TimeSpan.FromMilliseconds(duration.Value));
	}

	private static string? ReadResult(JsonNode? content) => content switch
	{
		null => null,
		JsonValue v when v.TryGetValue<string>(out var s) => s,
		JsonArray array => string.Join("\n", array.Select(b => Str(b?["type"]) == "text" ? Str(b?["text"]) : b?.ToJsonString()).Where(s => s is not null)),
		_ => content.ToJsonString(),
	};

	private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

	private static double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

	private static string Trim(string s) => s.Length <= 500 ? s : s[..500] + "…";
}
