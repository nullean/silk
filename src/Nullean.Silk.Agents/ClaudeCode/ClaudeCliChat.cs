using System.Text.Json;
using System.Text.Json.Nodes;
using Nullean.Silk.Judging;
using Nullean.Silk.Running;

namespace Nullean.Silk.Agents.ClaudeCode;

/// <summary>
/// A chat model reached through the logged-in <c>claude</c> CLI (<c>claude -p</c>), with no MCP servers and no API key beyond the
/// user's Claude Code login. The cli judge's counterpart for the simulated user.
/// </summary>
/// <param name="model">The model to pass as <c>--model</c>, or null for Claude Code's default.</param>
public sealed class ClaudeCliChat(string? model = null) : IChatClient
{
	/// <inheritdoc />
	public string Model { get; } = model ?? "claude (cli)";

	/// <inheritdoc />
	public async Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
	{
		List<string> arguments = ["-p", system + "\n\n" + user, "--output-format", "json", "--strict-mcp-config"];
		if (model is not null)
			arguments.AddRange(["--model", model]);
		ProcessResult result;
		try
		{
			result = await ProcessRunner.RunAsync("claude", arguments, null, null, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
		}
		catch (InvalidOperationException e)
		{
			throw new HttpRequestException(e.Message);
		}

		if (result.TimedOut)
			throw new HttpRequestException("claude -p did not exit in time.");
		return ReadResult(result.StdOut);
	}

	/// <summary>Reads the <c>--output-format json</c> envelope's <c>result</c>. Separate from the process so it is testable.</summary>
	/// <param name="stdout">What claude wrote.</param>
	/// <exception cref="JudgeFormatException">It is not the envelope, or it reports an error.</exception>
	public static string ReadResult(string stdout)
	{
		JsonNode? root;
		try
		{
			root = JsonNode.Parse(stdout);
		}
		catch (JsonException e)
		{
			throw new JudgeFormatException($"claude -p did not write JSON: {e.Message}");
		}

		if (root?["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var isError) && isError)
			throw new JudgeFormatException("claude -p reported an error: " + JudgeFormat.Trim(root["result"]?.ToString() ?? "", 300));
		return root?["result"] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0
			? text
			: throw new JudgeFormatException("claude -p's JSON has no result.");
	}
}
