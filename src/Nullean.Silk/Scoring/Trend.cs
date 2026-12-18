using System.Globalization;
using System.Text;

namespace Nullean.Silk.Scoring;

/// <summary>One stored run on a trend: how it scored and what it cost.</summary>
/// <param name="Name">The run's folder name.</param>
/// <param name="Summary">The run's results.</param>
/// <param name="CostUsd">What the trials that reported a cost spent; null when none did.</param>
/// <param name="CostedTrials">How many trials reported a cost.</param>
/// <param name="Trials">How many trials the run holds.</param>
/// <param name="CostEstimated">At least one cost was estimated from a price table.</param>
public sealed record TrendPoint(string Name, RunSummary Summary, double? CostUsd, int CostedTrials, int Trials, bool CostEstimated);

/// <summary>Pass rate and cost over stored runs, oldest first: whether a suite is drifting.</summary>
public static class Trend
{
	/// <summary>The runs as a table, with the change in pass rate from the run before.</summary>
	/// <param name="points">The runs, in the order to show.</param>
	public static string Render(IReadOnlyList<TrendPoint> points)
	{
		List<string[]> rows = [["run", "pass rate", "change", "trials", "cost"]];
		TrendPoint? previous = null;
		foreach (var p in points)
		{
			var rate = p.Summary.PassRate;
			var cost = p.CostUsd is not { } usd
				? "n/a"
				: $"${usd.ToString("0.0000", CultureInfo.InvariantCulture)}{(p.CostEstimated ? " (estimated)" : "")}{(p.CostedTrials < p.Trials ? $" ({p.CostedTrials}/{p.Trials} trials priced)" : "")}";
			rows.Add([
				p.Name,
				rate.ToString("0%", CultureInfo.InvariantCulture),
				previous is null ? "" : (rate - previous.Summary.PassRate).ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture),
				p.Trials.ToString(CultureInfo.InvariantCulture),
				cost
			]);
			previous = p;
		}

		var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => r[i].Length)).ToArray();
		var sb = new StringBuilder();
		foreach (var row in rows)
			sb.AppendLine(string.Join("  ", row.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd());
		if (points.Count >= 2)
		{
			var first = points[0].Summary.PassRate;
			var last = points[^1].Summary.PassRate;
			sb.AppendLine(CultureInfo.InvariantCulture, $"{points.Count} runs: pass rate {first:0%} -> {last:0%} ({last - first:+0.0%;-0.0%;0.0%}).");
		}

		return sb.ToString();
	}
}
