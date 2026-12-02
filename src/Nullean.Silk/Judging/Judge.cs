using System.Text.Json.Nodes;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Judging;

/// <summary>A judge's verdict on one run.</summary>
/// <param name="Pass">Whether the run met the criteria.</param>
/// <param name="Reasons">Why, in a few specific sentences.</param>
public sealed record Verdict(bool Pass, string Reasons);

/// <summary>Grades a transcript against a scenario's written criteria.</summary>
public interface IJudge
{
	/// <summary>Grades one run.</summary>
	/// <param name="prompt">The task the agent was given.</param>
	/// <param name="successCriteria">What success looks like.</param>
	/// <param name="transcript">What the agent did.</param>
	/// <param name="cancellationToken">Cancels the grading.</param>
	Task<Verdict> GradeAsync(string prompt, string successCriteria, Transcript transcript, CancellationToken cancellationToken);
}

/// <summary>The judge prompt and the parsing of the judge's answer, shared by every judge that talks to a model.</summary>
public static class JudgeFormat
{
	/// <summary>
	/// The prompt. The judge sees the task, the tool calls with their inputs and whether each errored, the final answer and the
	/// criteria. It does not see tool results: that is a known gap, closed by a later change.
	/// </summary>
	/// <param name="prompt">The task the agent was given.</param>
	/// <param name="successCriteria">What success looks like.</param>
	/// <param name="transcript">What the agent did.</param>
	public static string BuildPrompt(string prompt, string successCriteria, Transcript transcript)
	{
		var calls = transcript.ToolCalls.Count == 0
			? "(none)"
			: string.Join(
				"\n",
				transcript.ToolCalls.Select(
					c =>
						$"- {c.Qualified}({Trim(c.Input?.ToJsonString() ?? "{}", 300)}) -> {(c.IsError == true ? "error" : c.IsError == false ? "ok" : "no result seen")}"
				)
			);

		return $$"""
			You are grading one run of an AI agent that was given a task and had access to one or more MCP servers. Judge ONLY
			whether the agent's behaviour met the stated criteria - do not judge code style or efficiency beyond what the
			criteria ask for.

			## The task the agent was given
			{{prompt}}

			## Tool calls the agent actually made, in order
			{{calls}}

			## The agent's final answer to the user
			{{transcript.FinalAnswer ?? "(none - the run did not complete normally)"}}

			## Success criteria
			{{successCriteria}}

			Respond with nothing but a single JSON object, no other text, no markdown fences:
			{"verdict": "pass" or "fail", "reasons": "a short, specific explanation referencing what the agent did or did not do"}
			""";
	}

	/// <summary>Parses the judge's answer. Anything that is not the expected JSON is a fail with the reason, never a pass.</summary>
	/// <param name="modelText">The text the model answered with.</param>
	public static Verdict ParseVerdict(string modelText)
	{
		var cleaned = StripMarkdownFence(modelText);
		try
		{
			var verdict = JsonNode.Parse(cleaned);
			var pass = verdict?["verdict"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Equals("pass", StringComparison.OrdinalIgnoreCase);
			var reasons = verdict?["reasons"] is JsonValue r && r.TryGetValue<string>(out var text) ? text : "(judge gave no reasons)";
			return new Verdict(pass, reasons);
		}
		catch (System.Text.Json.JsonException e)
		{
			return new Verdict(false, $"judge's verdict was not the expected JSON shape: {e.Message}\nraw: {Trim(cleaned, 300)}");
		}
	}

	private static string StripMarkdownFence(string text)
	{
		var t = text.Trim();
		if (!t.StartsWith("```", StringComparison.Ordinal))
			return t;
		var firstNewline = t.IndexOf('\n');
		var lastFence = t.LastIndexOf("```", StringComparison.Ordinal);
		return firstNewline < 0 || lastFence <= firstNewline ? t : t[(firstNewline + 1)..lastFence].Trim();
	}

	/// <summary>Cuts <paramref name="s"/> to at most <paramref name="max"/> characters, marking the cut.</summary>
	/// <param name="s">The text.</param>
	/// <param name="max">The most characters to keep.</param>
	public static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
