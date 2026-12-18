using System.Globalization;
using System.Text;
using Nullean.Silk.Model;

namespace Nullean.Silk.Scoring;

/// <summary>
/// What a run says about prompts and sets of scenarios: how a scenario fares across its prompt wordings, and how the train, validation and
/// holdout splits fared. Both read a <see cref="RunSummary"/> against the suite's scenarios, so they work on any saved run.
/// </summary>
public static class Robustness
{
	/// <summary>How far the train pass rate may sit above the validation one before the report says so.</summary>
	public const double OverfitGap = 0.2;

	/// <summary>
	/// A table of every scenario that has prompt variants: the pass rate of each wording, the worst, and all trials together. Empty when no
	/// scenario of the run has variants. A scenario is robust when its worst wording is as good as its best.
	/// </summary>
	/// <param name="scenarios">The suite's scenarios (variants already expanded).</param>
	/// <param name="run">The run to read.</param>
	public static string RenderVariants(IReadOnlyList<Scenario> scenarios, RunSummary run)
	{
		var scores = run.Scenarios.ToDictionary(s => s.Id, StringComparer.Ordinal);
		List<string> lines = [];
		foreach (var group in scenarios.Where(s => s.Group is not null).GroupBy(s => s.Group, StringComparer.Ordinal))
		{
			var ran = group.Where(s => scores.TryGetValue(s.Id, out var score) && score.Trials > 0).OrderBy(s => s.Variant).ToList();
			if (ran.Count < 2)
				continue;
			var rates = ran.Select(s => (s.Variant, scores[s.Id].PassRate)).ToList();
			var trials = ran.Sum(s => scores[s.Id].Trials);
			var passes = ran.Sum(s => scores[s.Id].Passes);
			var worst = rates.Min(r => r.PassRate);
			var best = rates.Max(r => r.PassRate);
			lines.Add(
				string.Create(
					CultureInfo.InvariantCulture,
					$"  {group.Key,-34}{ran.Count,-10}{worst,-8:0%}{(double)passes / trials,-8:0%}{string.Join("  ", rates.Select(r => $"{r.Variant}: {r.PassRate:0%}"))}{(best - worst > 1e-9 ? "   <- the wording matters" : "")}"
				)
			);
		}

		if (lines.Count == 0)
			return "";
		var sb = new StringBuilder();
		sb.AppendLine("prompt variants (pass rate of the worst wording, of all trials together, and of each wording):");
		sb.AppendLine(CultureInfo.InvariantCulture, $"  {"scenario",-34}{"wordings",-10}{"worst",-8}{"pooled",-8}each");
		foreach (var line in lines)
			sb.AppendLine(line);
		return sb.ToString();
	}

	/// <summary>
	/// A table of the splits the run's scenarios belong to, with the pass rate of each, and a note when the training set passes much more
	/// than the validation set. Empty when no scenario of the run names a split.
	/// </summary>
	/// <param name="scenarios">The suite's scenarios.</param>
	/// <param name="run">The run to read.</param>
	public static string RenderSplits(IReadOnlyList<Scenario> scenarios, RunSummary run)
	{
		var scores = run.Scenarios.ToDictionary(s => s.Id, StringComparer.Ordinal);
		var rows = Scenario
			.Splits
			.Select(split =>
			{
				var ran = scenarios.Where(s => s.Split == split && scores.TryGetValue(s.Id, out var score) && score.Trials > 0).ToList();
				return (Split: split, Scenarios: ran.Count, Trials: ran.Sum(s => scores[s.Id].Trials), Passes: ran.Sum(s => scores[s.Id].Passes));
			})
			.Where(r => r.Trials > 0)
			.ToList();
		if (rows.Count == 0)
			return "";
		var sb = new StringBuilder();
		sb.AppendLine("by split:");
		sb.AppendLine(CultureInfo.InvariantCulture, $"  {"split",-12}{"scenarios",-11}{"trials",-8}pass rate");
		foreach (var (split, count, trials, passes) in rows)
		{
			var (low, high) = Statistics.Wilson(passes, trials);
			sb.AppendLine(
				CultureInfo.InvariantCulture,
				$"  {split,-12}{count,-11}{trials,-8}{(double)passes / trials:0%} ({passes}/{trials}; 95% between {low:0%} and {high:0%})"
			);
		}

		var (_, _, trainTrials, trainPasses) = rows.FirstOrDefault(r => r.Split == "train");
		var (_, _, validationTrials, validationPasses) = rows.FirstOrDefault(r => r.Split == "validation");
		if (trainTrials > 0 && validationTrials > 0)
		{
			var gap = ((double)trainPasses / trainTrials) - ((double)validationPasses / validationTrials);
			if (gap > OverfitGap + 1e-9)
				sb.AppendLine(CultureInfo.InvariantCulture, $"  train passes {gap:0%} more than validation: the wording may be tuned to the training prompts.");
		}

		return sb.ToString();
	}
}
