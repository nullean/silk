using System.Globalization;
using Nullean.Silk.Judging;

namespace Nullean.Silk.Reporting;

/// <summary>
/// What went wrong in a scenario, collected once for every output that has to say so (JUnit, GitHub annotations): a run that
/// failed, the deterministic checks and <c>outcome:</c> commands that did not hold, and each rubric criterion that did not pass.
/// An <c>unknown</c> ruling is listed as a failure: it does not pass.
/// </summary>
internal static class Failures
{
	/// <summary>The agent run itself failed and left no answer (could not start, timed out, no result): an error, not a failed expectation.</summary>
	/// <param name="result">The scenario's result.</param>
	public static bool IsRunError(ScenarioResult result) => result.Transcript.RunFailed && result.Transcript.FinalAnswer is null;

	/// <summary>One line per problem, most fundamental first; empty when the scenario passed.</summary>
	/// <param name="result">The scenario's result.</param>
	public static IReadOnlyList<string> Lines(ScenarioResult result)
	{
		if (result.Pass)
			return [];
		List<string> lines = [];
		if (result.Transcript.RunFailed)
			lines.Add($"run failed: {Flatten(result.Transcript.FailureReason ?? "no reason given")}");
		foreach (var violation in result.StructuralViolations)
			lines.Add($"check: {Flatten(violation)}");
		foreach (var violation in result.OutcomeViolations ?? [])
			lines.Add($"outcome: {Flatten(violation)}");
		if (result.Verdict.Criteria is { Count: > 0 } criteria)
		{
			foreach (var c in criteria.Where(c => c.Outcome != CriterionOutcome.Pass))
			{
				var word = c.Outcome == CriterionOutcome.Fail ? "failed" : "unknown (does not pass)";
				var evidence = c.Evidence.Length > 0 ? $" Evidence: \"{Flatten(c.Evidence)}\"{(c.EvidenceFound ? "" : " (not found in the transcript)")}" : "";
				lines.Add(string.Create(CultureInfo.InvariantCulture, $"rubric {c.Number}, {word}: {Flatten(c.Criterion)}.{evidence}"));
			}
		}
		else if (!result.Verdict.Pass)
		{
			lines.Add($"judge: {Flatten(result.Verdict.Reasons)}");
		}

		if (lines.Count == 0)
			lines.Add("failed"); // cannot happen while Pass is derived from these, kept so a failure is never silent
		return lines;
	}

	private static string Flatten(string text) => text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ').Trim();
}
