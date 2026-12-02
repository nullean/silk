using System.Text;
using System.Text.Json.Nodes;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.Acp;

/// <summary>
/// Builds a <see cref="Transcript"/> from an ACP conversation. It is a pure function of the recorded messages, so it is tested on
/// captured conversations. Tool calls come from <c>session/update</c> notifications (<c>tool_call</c>, then
/// <c>tool_call_update</c>s), the final answer is the agent's message text after its last tool call.
/// </summary>
public static class AcpTranscript
{
	/// <summary>One recorded message per line as <c>{"from":"agent"|"client","message":{...}}</c>, the form saved as the raw output.</summary>
	/// <param name="log">The conversation.</param>
	public static string ToRawOutput(IEnumerable<AcpMessage> log) =>
		string.Join('\n', log.Select(m => new JsonObject { ["from"] = m.FromAgent ? "agent" : "client", ["message"] = m.Message.DeepClone() }.ToJsonString())) +
			"\n";

	/// <summary>Reads a raw output written by <see cref="ToRawOutput"/>.</summary>
	/// <param name="raw">The raw output.</param>
	public static IReadOnlyList<AcpMessage> FromRawOutput(string raw)
	{
		List<AcpMessage> log = [];
		foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			if (JsonNode.Parse(line) is JsonObject o && o["message"] is JsonObject message)
				log.Add(new AcpMessage(o["from"]?.GetValue<string>() == "agent", message));
		}

		return log;
	}

	/// <summary>Builds the transcript.</summary>
	/// <param name="log">The conversation.</param>
	/// <param name="failure">Why the run failed (the agent errored, died or timed out), or null.</param>
	/// <param name="stderr">What the agent wrote to standard error.</param>
	/// <param name="configuredServers">The names of the servers the suite gave the agent, used to tell an MCP tool from a built-in one.</param>
	public static Transcript Build(IReadOnlyList<AcpMessage> log, string? failure, string stderr, IReadOnlyCollection<string> configuredServers)
	{
		var prompt = log.Where(m => m.FromAgent && m.Message["result"]?["stopReason"] is not null).Select(m => m.Message["result"]).LastOrDefault();
		var stopReason = Str(prompt?["stopReason"]);
		Dictionary<string, ToolCall> calls = [];
		List<string> order = [];
		var answer = new StringBuilder();
		foreach (var m in log.Where(m => m.FromAgent && m.Message["method"]?.GetValue<string>() == "session/update"))
		{
			if (m.Message["params"]?["update"] is not JsonObject update)
				continue;
			switch (Str(update["sessionUpdate"]))
			{
				case "agent_message_chunk":
					if (Str(update["content"]?["text"]) is { } text)
						answer.Append(text);
					break;
				case "tool_call":
					answer.Clear(); // what the agent said before a tool call is narration, not the answer
					Apply(update, calls, order, configuredServers);
					break;
				case "tool_call_update":
					Apply(update, calls, order, configuredServers);
					break;
			}
		}

		failure ??= ErrorFrom(log);
		if (failure is null && stopReason is null)
			failure = $"the prompt never finished (no stopReason); see the raw output.\nstderr: {Trim(stderr)}";
		else if (failure is null && stopReason is not ("end_turn" or "max_tokens" or "max_turn_requests" or "cancelled"))
			failure = $"the agent stopped with '{stopReason}'.";
		else if (failure is null && stopReason == "refusal")
			failure = "the agent refused.";
		var final = answer.Length > 0 ? answer.ToString().Trim() : null;
		return new Transcript(ToRawOutput(log), [.. order.Select(id => calls[id])], final, failure is not null, failure, ReadUsage(prompt?["usage"]), []);
	}

	/// <summary>The last JSON-RPC error the agent answered with, worded for a person; -32000 is ACP's "authentication required".</summary>
	private static string? ErrorFrom(IReadOnlyList<AcpMessage> log)
	{
		var error = log.Where(m => m.FromAgent && m.Message["error"] is JsonObject).Select(m => (JsonObject)m.Message["error"]!).LastOrDefault();
		if (error is null)
			return null;
		var message = Str(error["message"]) ?? "error";
		return error["code"] is JsonValue v && v.TryGetValue<int>(out var code) && code == -32000
			? $"the agent needs authentication or is unavailable: {message}"
			: $"the agent answered with an error: {message}";
	}

	private static void Apply(JsonObject update, Dictionary<string, ToolCall> calls, List<string> order, IReadOnlyCollection<string> configured)
	{
		if (Str(update["toolCallId"]) is not { } id)
			return;
		var status = Str(update["status"]);
		calls.TryGetValue(id, out var previous);
		var (server, name) = Identify(update, previous, configured);
		var result = ResultText(update) ?? previous?.Result;
		bool? isError = status switch
		{
			"failed" => true,
			"completed" => false,
			_ => previous?.IsError,
		};
		var input = update["rawInput"] is { } raw ? raw.DeepClone() : previous?.Input;
		if (!calls.ContainsKey(id))
			order.Add(id);
		calls[id] = new ToolCall(id, server ?? previous?.Server, name ?? previous?.Name ?? "(unnamed)", input, result, isError);
	}

	/// <summary>
	/// ACP does not say which MCP server a tool came from. Agents put it in the call's title: Copilot as <c>server-tool</c> (verified),
	/// and the usual conventions <c>mcp__server__tool</c>, <c>server_tool</c>, <c>server/tool</c> and <c>server.tool</c> are tried too
	/// (not verified on any agent here). The longest configured server name that fits wins, so a server called <c>a</c> does not steal
	/// <c>a-b-tool</c> from a server called <c>a-b</c>. A title that fits no configured server is a built-in tool, named by its title.
	/// </summary>
	private static (string? Server, string? Name) Identify(JsonObject update, ToolCall? previous, IReadOnlyCollection<string> configured)
	{
		var title = Str(update["title"]);
		if (title is null)
			return (previous?.Server, previous?.Name ?? Str(update["kind"]));
		return Identify(title, configured);
	}

	/// <summary>Splits a tool title into the configured server it names and the tool, or a built-in tool named by the title.</summary>
	/// <param name="title">The call's title.</param>
	/// <param name="configured">The names of the servers the suite gave the agent.</param>
	public static (string? Server, string? Name) Identify(string title, IReadOnlyCollection<string> configured)
	{
		foreach (var server in configured.OrderByDescending(c => c.Length))
		{
			foreach (var prefix in new[] { $"mcp__{server}__", $"{server}-", $"{server}_", $"{server}/", $"{server}." })
			{
				if (title.StartsWith(prefix, StringComparison.Ordinal) && title.Length > prefix.Length)
					return (server, title[prefix.Length..]);
			}
		}

		return (null, title);
	}

	private static string? ResultText(JsonObject update)
	{
		var sb = new StringBuilder();
		foreach (var part in (update["content"] as JsonArray ?? []).OfType<JsonObject>())
		{
			if (Str(part["content"]?["text"]) is { } text)
				sb.Append(text);
		}

		if (sb.Length > 0)
			return sb.ToString();
		return update["rawOutput"] is { } output ? (output is JsonValue v && v.TryGetValue<string>(out var s) ? s : output.ToJsonString()) : null;
	}

	/// <summary>
	/// The token counts of the prompt's response. ACP reports them optionally; Copilot's <c>inputTokens</c> includes the cache reads
	/// and writes (two captures: input 31569 with 31565 written, input 36757 with 18173 read and 18388 written), so they are taken out,
	/// as for Codex, to match Claude's convention of input as the uncached part.
	/// </summary>
	private static Usage? ReadUsage(JsonNode? usage)
	{
		if (usage is not JsonObject)
			return null;
		var input = Num(usage["inputTokens"]);
		var read = Num(usage["cachedReadTokens"]);
		var write = Num(usage["cachedWriteTokens"]);
		return new Usage(
			input is null ? null : (long)(input.Value - (read ?? 0) - (write ?? 0)),
			(long?)Num(usage["outputTokens"]),
			(long?)read,
			null,
			null,
			null
		);
	}

	private static double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

	private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

	private static string Trim(string s) => s.Length <= 500 ? s : s[..500] + "…";
}
