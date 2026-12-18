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

/// <summary>Which way an axis, or one row of it, moved against what it is compared with.</summary>
public enum Direction
{
	/// <summary>It got better.</summary>
	Better,

	/// <summary>It did not move, or moved less than the noise.</summary>
	Same,

	/// <summary>It got worse.</summary>
	Worse,

	/// <summary>Some of it got better and some got worse.</summary>
	Mixed,
}

/// <summary>One line of an axis's table: a scenario, a rate or a figure, before and after.</summary>
/// <param name="Name">What it is: a scenario id, a skill, "Trigger rate", "Turns per trial".</param>
/// <param name="Before">The figure before, as shown.</param>
/// <param name="After">The figure now, as shown.</param>
/// <param name="Change">The change, as shown (<c>+100 pts</c>, <c>-25%</c>), or empty.</param>
/// <param name="Direction">Which way this row moved.</param>
/// <param name="Notes">The numbers of the axis's notes this row refers to, from 1.</param>
/// <param name="Delta">How far it moved as a signed fraction: a change of rate (0.5 is 50 points), or of a cost figure relative to before.</param>
public sealed record AxisRow(string Name, string Before, string After, string Change, Direction Direction, IReadOnlyList<int>? Notes = null, double Delta = 0);

/// <summary>One axis of a run: which way it moved, and the table behind that.</summary>
/// <param name="Group">The group the axis sits under: <c>Discovery</c> (is it found), <c>Execution</c> (is it used right), <c>Value</c> (does it pay off) or <c>Durability</c> (does it hold up).</param>
/// <param name="Axis">The axis's name.</param>
/// <param name="Question">The question the axis answers.</param>
/// <param name="Direction">Which way the axis moved as a whole.</param>
/// <param name="Headline">What moved, in one line.</param>
/// <param name="Rows">The table: one row per scenario or figure.</param>
/// <param name="Notes">Footnotes to the table, numbered from 1 in the order given.</param>
public sealed record AxisStatus(
	string Group,
	string Axis,
	string Question,
	Direction Direction,
	string Headline,
	IReadOnlyList<AxisRow> Rows,
	IReadOnlyList<string> Notes
)
{
	/// <summary>
	/// This axis cut down to the rows that got better or worse (the ones that stayed the same are left out), with only the notes those rows
	/// refer to, renumbered; null when no row moved.
	/// </summary>
	public AxisStatus? OnlyMoved()
	{
		var rows = Rows.Where(r => r.Direction is Direction.Better or Direction.Worse).ToList();
		if (rows.Count == 0)
			return null;
		var used = rows.SelectMany(r => r.Notes ?? []).Distinct().OrderBy(n => n).ToList();
		var renumbered = rows.Select(r => r with { Notes = r.Notes?.Select(n => used.IndexOf(n) + 1).ToList() }).ToList();
		return this with { Rows = renumbered, Notes = [.. used.Select(n => Notes[n - 1])] };
	}
}

/// <summary>
/// Reads a run along the axes silk evaluates (see "What silk evaluates" in the docs) and says which way each moved: against a baseline run
/// for most, and for uplift between the suite's own first two arms. An axis that cannot be read from what a run saves (well-formed,
/// correct use, safety, selection in a bundle, truth) or has nothing to compare with is not returned: it was not measured, which is
/// not the same as unchanged.
/// </summary>
public static class AxisReport
{
	/// <summary>A cost or footprint figure must move by at least this share to count: agent runs vary from one run to the next, and a smaller move is noise.</summary>
	public const double CostFall = 0.10;

	/// <summary>
	/// A cost figure must also move by this much in absolute terms (a turn, 500 tokens, two tenths of a cent per trial) before it counts:
	/// 10% of a few hundred tokens is noise, and a report that calls noise "worse" teaches people to skip it.
	/// </summary>
	public const double MinTurns = 1, MinTokens = 500, MinDollars = 0.002;

	private const double Eps = 1e-9;

	private static readonly string[] Order = ["Trigger", "Outcome", "Uplift", "Cost", "Reliability", "Drift"];

	/// <summary>The axes that moved, each cut down to the rows that got better or worse: what stayed the same is left out.</summary>
	/// <param name="candidate">The run being reported.</param>
	/// <param name="baseline">The run to compare against, or null for none.</param>
	/// <param name="other">The suite's second arm, which the first arm (<paramref name="candidate"/>) is compared with for uplift, or null for none.</param>
	/// <param name="otherName">The second arm's name.</param>
	/// <param name="candidateName">The first arm's name, or null.</param>
	public static IReadOnlyList<AxisStatus> Changes(
		IReadOnlyList<TrialPoint> candidate,
		IReadOnlyList<TrialPoint>? baseline,
		IReadOnlyList<TrialPoint>? other = null,
		string? otherName = null,
		string? candidateName = null
	) => [.. Evaluate(candidate, baseline, other, otherName, candidateName).Select(a => a.OnlyMoved()).OfType<AxisStatus>()];

	/// <summary>Every axis that could be read, in the docs' order, whichever way it moved.</summary>
	/// <param name="candidate">The run being reported.</param>
	/// <param name="baseline">The run to compare against, or null for none.</param>
	/// <param name="other">The suite's second arm, which the first arm is compared with for uplift, or null for none.</param>
	/// <param name="otherName">The second arm's name.</param>
	/// <param name="candidateName">The first arm's name, or null.</param>
	public static IReadOnlyList<AxisStatus> Evaluate(
		IReadOnlyList<TrialPoint> candidate,
		IReadOnlyList<TrialPoint>? baseline,
		IReadOnlyList<TrialPoint>? other = null,
		string? otherName = null,
		string? candidateName = null
	)
	{
		List<AxisStatus> found = [];
		if (baseline is not null)
		{
			var reliable = Reliability(candidate, baseline);
			Add(found, Activation(candidate, baseline));
			Add(found, Outcome(candidate, baseline, reliable));
			Add(found, reliable?.Status);
			Add(found, Cost(candidate, baseline, CostFall));
			Add(found, Versions(candidate, baseline));
		}

		if (other is not null)
			Add(found, Uplift(candidate, other, candidateName ?? "first arm", otherName ?? "second arm"));
		return [.. found.OrderBy(a => Array.IndexOf(Order, a.Axis))];
	}

	private static void Add(List<AxisStatus> list, AxisStatus? status)
	{
		if (status is not null)
			list.Add(status);
	}

	/// <summary>The direction of an axis from its rows: better and worse together are mixed.</summary>
	private static Direction Overall(IReadOnlyList<AxisRow> rows)
	{
		var better = rows.Any(r => r.Direction == Direction.Better);
		var worse = rows.Any(r => r.Direction == Direction.Worse);
		return better && worse ? Direction.Mixed : better ? Direction.Better : worse ? Direction.Worse : Direction.Same;
	}

	private static AxisStatus Make(
		string group,
		string axis,
		string question,
		IReadOnlyList<AxisRow> rows,
		IReadOnlyList<string> notes,
		string better,
		string worse
	)
	{
		var direction = Overall(rows);
		return new AxisStatus(
			group,
			axis,
			question,
			direction,
			direction switch
			{
				Direction.Better => better,
				Direction.Worse => worse,
				Direction.Mixed => "Some got better and some got worse.",
				_ => "No change.",
			},
			rows,
			notes
		);
	}

	private static Direction Move(double delta, bool higherIsBetter) =>
		Math.Abs(delta) <= Eps ? Direction.Same : (delta > 0) == higherIsBetter ? Direction.Better : Direction.Worse;

	private static string Points(double delta) => string.Create(CultureInfo.InvariantCulture, $"{delta * 100:+0;-0;0} pts");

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

	private static AxisStatus? Activation(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline)
	{
		if (Stats(candidate) is not { } now || Stats(baseline) is not { } before)
			return null;
		List<AxisRow> rows = [];
		if (now.TriggerRate is { } nt && before.TriggerRate is { } bt)
			rows.Add(
				new AxisRow(
					"Trigger rate",
					string.Create(CultureInfo.InvariantCulture, $"{bt:0%} ({before.Triggered}/{before.ExpectedTrials})"),
					string.Create(CultureInfo.InvariantCulture, $"{nt:0%} ({now.Triggered}/{now.ExpectedTrials})"),
					Points(nt - bt),
					Move(nt - bt, true),
					Delta: nt - bt
				)
			);
		if (now.FalseTriggerRate is { } nf && before.FalseTriggerRate is { } bf)
			rows.Add(
				new AxisRow(
					"False-trigger rate",
					string.Create(CultureInfo.InvariantCulture, $"{bf:0%} ({before.FalseTriggers}/{before.QuietTrials})"),
					string.Create(CultureInfo.InvariantCulture, $"{nf:0%} ({now.FalseTriggers}/{now.QuietTrials})"),
					Points(nf - bf),
					Move(nf - bf, false),
					Delta: nf - bf
				)
			);
		return rows.Count == 0
			? null
			: Make(
				"Discovery",
				"Trigger",
				"Does the agent pick your tool or load your skill, and stay out when it should?",
				rows,
				[],
				rows.Count == 2 && rows.All(r => r.Direction == Direction.Better)
					? "The skill loads more reliably and fires less when it should not."
					: rows[0].Name == "Trigger rate" && rows[0].Direction == Direction.Better
						? "The skill loads more reliably when it should."
						: "The skill fires less when it should not.",
				"The skill loads less reliably or fires when it should not."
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

	/// <summary>The reliability axis, and the scenarios on it that now pass every trial (so outcome does not list them a second time).</summary>
	private sealed record ReliabilityRead(AxisStatus Status, HashSet<string> NowEveryTrial);

	/// <summary>pass^n: scenarios run more than once, each a row; better when every trial passes now and did not before, worse the other way round.</summary>
	private static ReliabilityRead? Reliability(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline)
	{
		var repeated = Pairs(candidate, baseline).Where(p => p.CTrials > 1).ToList();
		if (repeated.Count == 0)
			return null;
		var rows = repeated.Select(p =>
		{
			var was = p.BPasses == p.BTrials;
			var is_ = p.CPasses == p.CTrials;
			return new AxisRow(
				p.Id,
				$"{p.BPasses}/{p.BTrials} trials",
				$"{p.CPasses}/{p.CTrials} trials",
				p.BTrials == p.CTrials ? string.Create(CultureInfo.InvariantCulture, $"{p.CPasses - p.BPasses:+0;-0;0} trials") : "",
				is_ && !was ? Direction.Better : was && !is_ ? Direction.Worse : Direction.Same,
				Delta: (p.CPasses / (double)p.CTrials) - (p.BPasses / (double)p.BTrials)
			);
		}).ToList();
		var better = rows.Count(r => r.Direction == Direction.Better);
		var status = Make(
			"Durability",
			"Reliability",
			"Does it work every time?",
			rows,
			[],
			better == 1 ? "1 scenario now passes every trial." : $"{better} scenarios now pass every trial.",
			"A scenario that passed every trial no longer does."
		);
		return new ReliabilityRead(status, [.. repeated.Where(p => p.CPasses == p.CTrials && p.BPasses < p.BTrials).Select(p => p.Id)]);
	}

	private static AxisStatus? Outcome(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline, ReliabilityRead? reliable)
	{
		var skip = reliable?.NowEveryTrial ?? [];
		var pairs = Pairs(candidate, baseline);
		if (pairs.Count == 0)
			return null;
		var rows = pairs
			.Where(p => !skip.Contains(p.Id))
			.Select(p =>
			{
				var delta = (p.CPasses / (double)p.CTrials) - (p.BPasses / (double)p.BTrials);
				return new AxisRow(
					p.Id,
					$"{p.BPasses}/{p.BTrials}",
					$"{p.CPasses}/{p.CTrials}",
					Points(delta),
					Move((p.CPasses * (double)p.BTrials) - (p.BPasses * (double)p.CTrials), true),
					Delta: delta
				);
			})
			.ToList();
		if (rows.Count == 0)
			return null;
		var better = rows.Count(r => r.Direction == Direction.Better);
		return Make(
			"Execution",
			"Outcome",
			"Did the job get done, and was it said well?",
			rows,
			[],
			better == 1 ? "1 scenario passes more often." : $"{better} scenarios pass more often.",
			"A scenario passes less often."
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

	/// <summary>The mean pass rate before and after as a row, and the paired test as the note it refers to.</summary>
	private static (AxisRow Row, string[] Notes, Comparison Comparison) Compared(Comparison c)
	{
		var note = string.Create(
			CultureInfo.InvariantCulture,
			$"Paired randomization test over {c.Paired} {(c.Paired == 1 ? "scenario" : "scenarios")}: {c.Wins} better, {c.Ties} the same, {c.Losses} worse. p = {c.PValue:0.####}."
		) + (c.Paired < 5 ? " Fewer than 5 pairs: the test cannot reach significance." : "");
		return (new AxisRow(
			"Mean pass rate",
			string.Create(CultureInfo.InvariantCulture, $"{c.BaselineMean:0%}"),
			string.Create(CultureInfo.InvariantCulture, $"{c.CandidateMean:0%}"),
			Points(c.MeanDelta),
			Move(c.MeanDelta, true),
			[1],
			c.MeanDelta
		), [note], c);
	}

	private static AxisStatus? Uplift(IReadOnlyList<TrialPoint> first, IReadOnlyList<TrialPoint> second, string firstName, string secondName)
	{
		// the second arm is the baseline of the comparison, as silk's own arm comparison reads it
		var c = Comparison.Compute(Summary(secondName, second), Summary(firstName, first));
		if (c.Paired == 0)
			return null;
		var (row, notes, _) = Compared(c);
		return Make(
			"Value",
			"Uplift",
			"Is the agent better off with it than without it?",
			[row with { Name = $"Mean pass rate, {secondName} → {firstName}" }],
			notes,
			string.Create(CultureInfo.InvariantCulture, $"{firstName} passes {c.CandidateMean:0%} of its scenarios, {secondName} {c.BaselineMean:0%}."),
			string.Create(CultureInfo.InvariantCulture, $"{firstName} passes {c.CandidateMean:0%} of its scenarios, {secondName} {c.BaselineMean:0%}.")
		);
	}

	private static AxisStatus? Versions(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline)
	{
		var c = Comparison.Compute(Summary("baseline", baseline), Summary("candidate", candidate));
		if (c.Paired == 0)
			return null;
		var (row, notes, _) = Compared(c);
		return Make(
			"Durability",
			"Drift",
			"Is this version better than the one before?",
			[row],
			notes,
			string.Create(CultureInfo.InvariantCulture, $"The mean pass rate rose from {c.BaselineMean:0%} to {c.CandidateMean:0%}."),
			string.Create(CultureInfo.InvariantCulture, $"The mean pass rate fell from {c.BaselineMean:0%} to {c.CandidateMean:0%}.")
		);
	}

	private static AxisStatus? Cost(IReadOnlyList<TrialPoint> candidate, IReadOnlyList<TrialPoint> baseline, double threshold)
	{
		var ids = Pairs(candidate, baseline).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
		List<AxisRow> rows = [];

		void Measure(string label, Func<Usage, double?> pick, string format, double floor)
		{
			var before = Mean(baseline, ids, pick);
			var now = Mean(candidate, ids, pick);
			if (before is not { } b || now is not { } n || b <= 0)
				return;
			rows.Add(
				new AxisRow(
					$"{label} per trial",
					b.ToString(format, CultureInfo.InvariantCulture),
					n.ToString(format, CultureInfo.InvariantCulture),
					string.Create(CultureInfo.InvariantCulture, $"{(n - b) / b:+0%;-0%;0%}"),
					Math.Abs(n - b) < floor
						? Direction.Same
						: n <= b * (1 - threshold) ? Direction.Better : n >= b * (1 + threshold) ? Direction.Worse : Direction.Same,
					Delta: (n - b) / b
				)
			);
		}

		Measure("Turns", u => u.Turns, "0.#", MinTurns);
		Measure("Tokens", u => u.InputTokens is null && u.OutputTokens is null ? null : (u.InputTokens ?? 0) + (u.OutputTokens ?? 0), "0", MinTokens);
		Measure("Cost", u => u.CostUsd, "$0.0000", MinDollars);
		return rows.Count == 0
			? null
			: Make(
				"Value",
				"Cost",
				"What does it cost in turns, tokens and dollars?",
				rows,
				[],
				"The same scenarios cost less.",
				"The same scenarios cost more."
			);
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
