// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/Report.cs); see DECISIONS.md.
using System.Globalization;
using System.Text;
using Nullean.Silk.Judging;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Reporting;

/// <summary>The outcome of one scenario.</summary>
/// <param name="ScenarioId">The scenario's id.</param>
/// <param name="Prompt">The prompt as sent, after placeholders were filled in.</param>
/// <param name="Transcript">What the agent did.</param>
/// <param name="Verdict">The judge's verdict.</param>
/// <param name="StructuralViolations">The deterministic checks that did not hold.</param>
/// <param name="Trial">Which trial of the scenario this is, from 1.</param>
/// <param name="OutcomeViolations">The <c>outcome:</c> commands that did not exit 0, with what they said. Null or empty means they all passed, or there were none.</param>
public sealed record ScenarioResult(
	string ScenarioId,
	string Prompt,
	Transcript Transcript,
	Verdict Verdict,
	IReadOnlyList<string> StructuralViolations,
	int Trial = 1,
	IReadOnlyList<string>? OutcomeViolations = null
)
{
	/// <summary>A structural or outcome violation always fails the scenario, whatever the judge said: these are facts, not opinion.</summary>
	public bool Pass => Verdict.Pass && StructuralViolations.Count == 0 && (OutcomeViolations ?? []).Count == 0;
}

/// <summary>Renders results as markdown.</summary>
public static class Report
{
	/// <summary>The markdown report for a run.</summary>
	/// <param name="suiteName">The suite's name.</param>
	/// <param name="agent">The agent that ran.</param>
	/// <param name="results">The scenario results.</param>
	/// <param name="skills">The skill names the suite gives an agent; when given, each trial reports which of them the agent activated.</param>
	/// <param name="scenarios">The suite's scenarios; when given, the report adds a table of prompt variants and of splits when the suite has any.</param>
	/// <param name="byActivation">The arm's pass rate split by whether its skill loaded; when given, the report carries it.</param>
	public static string Render(
		string suiteName,
		string agent,
		IReadOnlyList<ScenarioResult> results,
		IReadOnlyCollection<string>? skills = null,
		IReadOnlyList<Nullean.Silk.Model.Scenario>? scenarios = null,
		UpliftByActivation? byActivation = null
	)
	{
		var sb = new StringBuilder();
		sb.AppendLine(CultureInfo.InvariantCulture, $"# {suiteName}: agentic eval report");
		sb.AppendLine();
		var repeated = results.Any(r => r.Trial > 1);
		sb.AppendLine(CultureInfo.InvariantCulture, $"{results.Count(r => r.Pass)}/{results.Count} {(repeated ? "trials" : "scenarios")} passed with {agent}.");
		sb.AppendLine();
		if (repeated)
		{
			sb.AppendLine(Summarize(suiteName, agent, results).RenderTable());
		}

		if (scenarios is not null)
		{
			var summary = Summarize(suiteName, agent, results);
			foreach (var section in new[] { Robustness.RenderVariants(scenarios, summary), Robustness.RenderSplits(scenarios, summary) }.Where(
				t => t.Length > 0
			))
			{
				sb.AppendLine("```");
				sb.Append(section);
				sb.AppendLine("```");
				sb.AppendLine();
			}
		}

		if (byActivation is not null)
		{
			sb.AppendLine("```");
			sb.Append(byActivation.Render());
			sb.AppendLine("```");
			sb.AppendLine();
		}

		foreach (var r in results)
		{
			sb.AppendLine(CultureInfo.InvariantCulture, $"## {(r.Pass ? "✓" : "✗")} {r.ScenarioId}{(repeated ? $" (trial {r.Trial})" : "")}");
			sb.AppendLine();
			sb.AppendLine(CultureInfo.InvariantCulture, $"**Prompt:** {r.Prompt}");
			sb.AppendLine();
			if (r.Transcript.RunFailed)
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Run failed:** {r.Transcript.FailureReason}");
			sb.AppendLine(
				CultureInfo.InvariantCulture,
				$"**Tool calls:** {(r.Transcript.ToolCalls.Count == 0 ? "(none)" : string.Join(", ", r.Transcript.ToolCalls.Select(c => c.Qualified)))}"
			);
			if (skills is { Count: > 0 })
			{
				var activated = Checking.SkillActivation.Detect(r.Transcript, skills);
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Skills activated:** {(activated.Count == 0 ? "(none)" : string.Join(", ", activated))}");
			}

			if (r.Transcript.Warnings is { Count: > 0 } warnings)
				sb.AppendLine(
					CultureInfo.InvariantCulture,
					$"**Agent warnings:** {string.Join(" | ", warnings.Select(w => w.Replace("\n", " ", StringComparison.Ordinal)))}"
				);
			if (UsageLine(r.Transcript.Usage) is { } usage)
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Usage:** {usage}");
			if (r.StructuralViolations.Count > 0)
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Structural violations:** {string.Join("; ", r.StructuralViolations)}");
			if (r.OutcomeViolations is { Count: > 0 } outcome)
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Outcome violations:** {string.Join("; ", outcome)}");
			if (r.Verdict.Criteria is { Count: > 0 } criteria)
			{
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Judge verdict:** {(r.Verdict.Pass ? "pass" : "fail")}");
				foreach (var c in criteria)
				{
					sb.AppendLine(CultureInfo.InvariantCulture, $"- {Mark(c.Outcome)} {c.Criterion}");
					if (c.Evidence.Length > 0)
						sb.AppendLine(
							CultureInfo.InvariantCulture,
							$"  - evidence: \"{c.Evidence.Replace("\n", " ", StringComparison.Ordinal)}\"{(c.EvidenceFound ? "" : " (not found in the transcript)")}"
						);
				}
			}
			else
			{
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Judge verdict:** {(r.Verdict.Pass ? "pass" : "fail")} - {r.Verdict.Reasons}");
			}

			if (r.Transcript.Turns is { Count: > 0 } turns)
			{
				sb.AppendLine();
				sb.AppendLine(CultureInfo.InvariantCulture, $"**Conversation ({turns.Count} turn(s), ended: {r.Transcript.Termination ?? "unknown"}):**");
				for (var i = 0; i < turns.Count; i++)
				{
					sb.AppendLine();
					sb.AppendLine(CultureInfo.InvariantCulture, $"{i + 1}. **User:** {turns[i].User.ReplaceLineEndings(" ")}");
					if (turns[i].ToolCalls.Count > 0)
						sb.AppendLine(CultureInfo.InvariantCulture, $"   - tool calls: {string.Join(", ", turns[i].ToolCalls.Select(c => c.Qualified))}");
					sb.AppendLine("   - **Agent:** " + (turns[i].Assistant ?? "(no answer)").Replace("\n", "\n     > ", StringComparison.Ordinal));
				}
			}
			else if (r.Transcript.FinalAnswer is { } answer)
			{
				sb.AppendLine();
				sb.AppendLine("**Agent's final answer:**");
				sb.AppendLine("> " + answer.Replace("\n", "\n> ", StringComparison.Ordinal));
			}

			sb.AppendLine();
		}

		return sb.ToString();
	}

	/// <summary>The scores of a run, one entry per scenario in first-seen order.</summary>
	/// <param name="suiteName">The suite's name.</param>
	/// <param name="agent">The agent that ran.</param>
	/// <param name="results">Every trial's result.</param>
	public static RunSummary Summarize(string suiteName, string agent, IReadOnlyList<ScenarioResult> results) =>
		new(
			suiteName,
			agent,
			[
				.. results.GroupBy(r => r.ScenarioId, StringComparer.Ordinal).Select(
					g => new ScenarioScore(g.Key, [.. g.OrderBy(r => r.Trial).Select(r => r.Pass)])
				)
			]
		);

	private static string Mark(CriterionOutcome outcome) => outcome switch
	{
		CriterionOutcome.Pass => "✓",
		CriterionOutcome.Fail => "✗",
		_ => "?",
	};

	private static string? UsageLine(Usage? usage)
	{
		if (usage is null)
			return null;
		List<string> parts = [];
		if (usage.Turns is { } turns)
			parts.Add($"{turns} turns");
		if (usage.InputTokens is { } input)
			parts.Add($"{input} in");
		if (usage.CachedTokens is { } cached)
			parts.Add($"{cached} cached");
		if (usage.OutputTokens is { } output)
			parts.Add($"{output} out");
		if (usage.CostUsd is { } cost)
			parts.Add($"${cost.ToString("0.0000", CultureInfo.InvariantCulture)}{(usage.CostEstimated ? " (estimated)" : "")}");
		return parts.Count == 0 ? null : string.Join(", ", parts);
	}
}
