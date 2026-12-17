using System.Globalization;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Reporting;

/// <summary>One trial of one scenario, reduced to what the axes read.</summary>
/// <param name="ScenarioId">The scenario's id.</param>
/// <param name="Trial">Which trial of the scenario this is, from 1.</param>
/// <param name="Pass">Whether it passed: the checks, the <c>outcome:</c> commands and the judge together.</param>
/// <param name="Usage">What the agent reported it cost, or null when it said nothing or the transcript is not at hand.</param>
/// <param name="Triggers">What the scenario says about skill activation (<c>triggers:</c>): a skill name, <c>none</c>, or null for no expectation.</param>
/// <param name="Activated">The skills the agent loaded, or null when the transcript is not at hand (a saved run that lost its trial files).</param>
public sealed record TrialPoint(string ScenarioId, int Trial, bool Pass, Usage? Usage, string? Triggers, IReadOnlyList<string>? Activated);

/// <summary>One axis on which a run got better.</summary>
/// <param name="Group">The group the axis sits under: <c>Discovery</c> (is it found), <c>Execution</c> (is it used right), <c>Value</c> (does it pay off) or <c>Durability</c> (does it hold up).</param>
/// <param name="Axis">The axis's name.</param>
/// <param name="Question">The question the axis answers.</param>
/// <param name="Headline">What got better, in one line.</param>
/// <param name="Details">The evidence behind the headline, one line each.</param>
public sealed record AxisImprovement(string Group, string Axis, string Question, string Headline, IReadOnlyList<string> Details);

/// <summary>
/// Reads a run along the axes silk evaluates (see "What silk evaluates" in the docs) and keeps only the ones that got better: against a
/// baseline run for most, and for uplift between the suite's own first two arms. An axis that is equal, worse or cannot be read from
/// what a run saves (well-formed, correct use, safety, selection in a bundle, truth) is never listed, and nothing is returned when no
/// axis got better.
/// </summary>
public static class AxisReport
{
	/// <summary>A cost or footprint figure must fall by at least this share to count: agent runs vary from one run to the next, and a smaller fall is noise.</summary>
	public const double CostFall = 0.10;

	private const double Eps = 1e-9;

	/// <summary>The axes that got better.</summary>
	/// <param name="candidate">The run being reported.</param>
	/// <param name="baseline">The run to compare against, or null for none.</param>
	/// <param name="other">The suite's second arm, which the first arm (<paramref name="candidate"/>) is compared with for uplift, or null for none.</param>
	/// <param name="otherName">The second arm's name.</param>
	/// <param name="candidateName">The first arm's name, or null.</param>
	public static IReadOnlyList<AxisImprovement> Improvements(
		IReadOnlyList<TrialPoint> candidate,
		IReadOnlyList<TrialPoint>? baseline,
		IReadOnlyList<TrialPoint>? other = null,
		string? otherName = null,
		string? candidateName = null
	)
	{
		List<AxisImprovement> found = [];
		if (baseline is not null)
		{
			Add(found, Activation(candidate, baseline));
			var everyTrial = NowEveryTrial(candidate, baseline);
			Add(found, Outcome(candidate, baseline, everyTrial.Select(p => p.Id).ToHashSet(StringComparer.Ordinal)));
			Add(found, Reliability(everyTrial));
			Add(found, Cost(candidate, baseline));
			Add(found, Versions(candidate, baseline));
		}

		if (other is not null)
			Add(found, Uplift(candidate, other, candidateName ?? "first arm", otherName ?? "second arm"));
		return [.. found.OrderBy(a => Array.IndexOf(Order, a.Axis))];
	}

	private static readonly string[] Order = ["Trigger", "Outcome", "Uplift", "Cost", "Reliability", "Drift"];

	private static void Add(List<AxisImprovement> list, AxisImprovement? improvement)
	{
		if (improvement is not null)
			list.Add(improvement);
	}

	private static TriggerStats? Stats(IReadOnlyList<TrialPoint> points)
	{
		int expected = 0, triggered = 0, quiet = 0, falseTriggers = 0;
		foreach (var p in points.Where(p => p.Triggers is not null && p.Activated is not null))
		{
			if (string.Equals(p.Triggers, "none", StringComparison.OrdinalIgnoreCase))
			{
				quiet++;
				if (p.Activated!.Count > 0)
					falseTriggers++;
			}
			else
			{
				expected++;
				if (p.Activated!.Contains(p.Triggers!))
					triggered++;
			}
		}

		return expected + quiet == 0 ? null : new TriggerStats(expected, triggered, quiet, falseTriggers);
	}

	private static AxisImprovement? Activation(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline)
	{
		if (Stats(candidate) is not { } now || Stats(baseline) is not { } before)
			return null;
		List<string> lines = [];
		if (now.TriggerRate is { } nt && before.TriggerRate is { } bt && nt > bt + Eps)
			lines.Add(
				string.Create(
					CultureInfo.InvariantCulture,
					$"Trigger rate {bt:0%} → {nt:0%} ({before.Triggered}/{before.ExpectedTrials} → {now.Triggered}/{now.ExpectedTrials})."
				)
			);
		if (now.FalseTriggerRate is { } nf && before.FalseTriggerRate is { } bf && nf < bf - Eps)
			lines.Add(
				string.Create(
					CultureInfo.InvariantCulture,
					$"False-trigger rate {bf:0%} → {nf:0%} ({before.FalseTriggers}/{before.QuietTrials} → {now.FalseTriggers}/{now.QuietTrials})."
				)
			);
		return lines.Count == 0
			? null
			: new AxisImprovement(
				"Discovery",
				"Trigger",
				"Does the agent pick your tool or load your skill, and stay out when it should?",
				lines.Count == 2
					? "The skill loads more reliably and fires less when it should not."
					: lines[0].StartsWith("Trigger", StringComparison.Ordinal)
						? "The skill loads more reliably when it should."
						: "The skill fires less when it should not.",
				lines
			);
	}

	/// <summary>Scenarios present in both runs with their pass rate in each, by id.</summary>
	private static List<(string Id, int BTrials, int BPasses, int CTrials, int CPasses)> Pairs(
		IReadOnlyList<TrialPoint> candidate,
		IReadOnlyList<TrialPoint> baseline
	)
	{
		var c = candidate.GroupBy(p => p.ScenarioId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (Trials: g.Count(), Passes: g.Count(p => p.Pass)));
		List<(string, int, int, int, int)> pairs = [];
		foreach (var g in baseline.GroupBy(p => p.ScenarioId, StringComparer.Ordinal))
		{
			if (c.TryGetValue(g.Key, out var now))
				pairs.Add((g.Key, g.Count(), g.Count(p => p.Pass), now.Trials, now.Passes));
		}

		return pairs;
	}

	/// <summary>pass^n: scenarios run more than once whose every trial passes now and did not before.</summary>
	private static List<(string Id, int BTrials, int BPasses, int CTrials, int CPasses)> NowEveryTrial(
		IReadOnlyList<TrialPoint> candidate,
		IReadOnlyList<TrialPoint> baseline
	) => [.. Pairs(candidate, baseline).Where(p => p.CTrials > 1 && p.CPasses == p.CTrials && p.BPasses < p.BTrials)];

	private static AxisImprovement? Reliability(List<(string Id, int BTrials, int BPasses, int CTrials, int CPasses)> now)
	{
		if (now.Count == 0)
			return null;
		return new AxisImprovement(
			"Durability",
			"Reliability",
			"Does it work every time?",
			now.Count == 1 ? "1 scenario now passes every trial." : $"{now.Count} scenarios now pass every trial.",
			[.. now.Select(p => $"{p.Id}: {p.BPasses}/{p.BTrials} → {p.CPasses}/{p.CTrials} trials passed.")]
		);
	}

	private static AxisImprovement? Outcome(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline, HashSet<string> alreadyReliable)
	{
		var better = Pairs(candidate, baseline)
			.Where(p => !alreadyReliable.Contains(p.Id) && (p.CPasses * (double)p.BTrials) > (p.BPasses * (double)p.CTrials) + Eps)
			.ToList();
		if (better.Count == 0)
			return null;
		return new AxisImprovement(
			"Execution",
			"Outcome",
			"Did the job get done, and was it said well?",
			better.Count == 1 ? "1 scenario passes more often." : $"{better.Count} scenarios pass more often.",
			[.. better.Select(p => $"{p.Id}: {p.BPasses}/{p.BTrials} → {p.CPasses}/{p.CTrials} passed.")]
		);
	}

	private static RunSummary Summary(string name, IReadOnlyList<TrialPoint> points) =>
		new(
			name,
			"",
			[
				.. points.GroupBy(p => p.ScenarioId, StringComparer.Ordinal).Select(
					g => new ScenarioScore(g.Key, [.. g.OrderBy(p => p.Trial).Select(p => p.Pass)])
				)
			]
		);

	private static string Compared(Comparison c) =>
		string.Create(
			CultureInfo.InvariantCulture,
			$"Mean pass rate {c.BaselineMean:0%} → {c.CandidateMean:0%} over {c.Paired} paired scenarios: {c.Wins} better, {c.Ties} the same, {c.Losses} worse; paired randomization test p = {c.PValue:0.####}."
		) + (c.Paired < 5 ? " Fewer than 5 pairs: the test cannot reach significance." : "");

	private static AxisImprovement? Uplift(IReadOnlyList<TrialPoint> first, IReadOnlyList<TrialPoint> second, string firstName, string secondName)
	{
		// the second arm is the baseline of the comparison, as silk's own arm comparison reads it
		var c = Comparison.Compute(Summary(secondName, second), Summary(firstName, first));
		if (c.Paired == 0 || c.MeanDelta <= Eps)
			return null;
		return new AxisImprovement(
			"Value",
			"Uplift",
			"Is the agent better off with it than without it?",
			string.Create(CultureInfo.InvariantCulture, $"{firstName} passes {c.CandidateMean:0%} of its scenarios, {secondName} {c.BaselineMean:0%}."),
			[Compared(c)]
		);
	}

	private static AxisImprovement? Versions(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline)
	{
		var c = Comparison.Compute(Summary("baseline", baseline), Summary("candidate", candidate));
		if (c.Paired == 0 || c.MeanDelta <= Eps)
			return null;
		return new AxisImprovement(
			"Durability",
			"Drift",
			"Is this version better than the one before?",
			string.Create(CultureInfo.InvariantCulture, $"The mean pass rate rose from {c.BaselineMean:0%} to {c.CandidateMean:0%}."),
			[Compared(c)]
		);
	}

	private static AxisImprovement? Cost(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline)
	{
		var ids = Pairs(candidate, baseline).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
		List<string> lines = [];

		void Measure(string label, Func<Usage, double?> pick, string format)
		{
			var before = Mean(baseline, ids, pick);
			var now = Mean(candidate, ids, pick);
			if (before is { } b && now is { } n && b > 0 && n <= b * (1 - CostFall))
				lines.Add(
					string.Create(
						CultureInfo.InvariantCulture,
						$"{label} per trial {b.ToString(format, CultureInfo.InvariantCulture)} → {n.ToString(format, CultureInfo.InvariantCulture)} ({(n - b) / b:+0%;-0%})."
					)
				);
		}

		Measure("Turns", u => u.Turns, "0.#");
		Measure("Tokens", u => u.InputTokens is null && u.OutputTokens is null ? null : (u.InputTokens ?? 0) + (u.OutputTokens ?? 0), "0");
		Measure("Cost", u => u.CostUsd, "$0.0000");
		return lines.Count == 0
			? null
			: new AxisImprovement("Value", "Cost", "What does it cost in turns, tokens and dollars?", "The same scenarios cost less.", lines);
	}

	/// <summary>The mean over the scenarios in <paramref name="ids"/> of each one's mean figure; null when no trial reported it.</summary>
	private static double? Mean(IReadOnlyList<TrialPoint> points, HashSet<string> ids, Func<Usage, double?> pick)
	{
		List<double> perScenario = [];
		foreach (var g in points.Where(p => ids.Contains(p.ScenarioId)).GroupBy(p => p.ScenarioId, StringComparer.Ordinal))
		{
			var values = g.Select(p => p.Usage is { } u ? pick(u) : null).Where(v => v is not null).Select(v => v!.Value).ToList();
			if (values.Count > 0)
				perScenario.Add(values.Average());
		}

		return perScenario.Count == 0 ? null : perScenario.Average();
	}
}
