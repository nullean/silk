// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/Judge.cs); see DECISIONS.md.
using System.Text.Json;
using System.Text.Json.Nodes;
using Nullean.Silk.Judging;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Agents.ClaudeCode;

/// <summary>
/// A second, separate <c>claude -p</c> call grades the transcript against the scenario's criteria. No MCP servers
/// (<c>--strict-mcp-config</c> with no config): the judge only reasons over text and never touches the servers under test.
/// Needs no API key beyond the user's Claude Code login.
/// </summary>
public sealed class ClaudeCliJudge : IJudge
{
	/// <inheritdoc />
	public async Task<Verdict> GradeAsync(string prompt, string successCriteria, Transcript transcript, CancellationToken cancellationToken)
	{
		var judgePrompt = JudgeFormat.BuildPrompt(prompt, successCriteria, transcript);
		ProcessResult result;
		try
		{
			result = await ProcessRunner.RunAsync(
				"claude",
				["-p", judgePrompt, "--output-format", "json", "--strict-mcp-config"],
				null,
				null,
				TimeSpan.FromMinutes(2),
				cancellationToken
			).ConfigureAwait(false);
		}
		catch (InvalidOperationException e)
		{
			return new Verdict(false, e.Message);
		}

		return ParseEnvelope(result.StdOut, !result.TimedOut, result.StdErr);
	}

	/// <summary>Reads the <c>--output-format json</c> envelope and the verdict inside it. Separate from the process so it is testable.</summary>
	/// <param name="stdout">What the judge process wrote.</param>
	/// <param name="processExited">False when the judge was killed on timeout.</param>
	/// <param name="stderr">What the judge process wrote to standard error.</param>
	public static Verdict ParseEnvelope(string stdout, bool processExited, string stderr)
	{
		if (!processExited)
			return new Verdict(false, $"judge process did not exit in time\nstderr: {JudgeFormat.Trim(stderr, 300)}");
		JsonNode? outer;
		try
		{
			outer = JsonNode.Parse(stdout);
		}
		catch (JsonException e)
		{
			return new Verdict(false, $"judge's own output was not JSON: {e.Message}\nraw: {JudgeFormat.Trim(stdout, 300)}");
		}

		var resultText = outer?["result"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : stdout;
		return JudgeFormat.ParseVerdict(resultText);
	}
}
