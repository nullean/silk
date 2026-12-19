using System.Globalization;
using System.Text;

namespace Nullean.Silk.Scoring;

/// <summary>One table of several runs, each compared with the same baseline: what <c>silk run</c> prints for a suite with arms and <c>silk compare</c> for several candidates.</summary>
public static class ComparisonTable
{
	/// <summary>The runs' names in <paramref name="runs"/> order, the baseline first, each with its pass rate, change against the baseline and paired test.</summary>
	/// <param name="runs">The baseline first, then every candidate, each with a name to show.</param>
	public static string Render(IReadOnlyList<(string Name, RunSummary Summary)> runs)
	{
		if (runs.Count == 0)
			return "";
		var (baselineName, baseline) = runs[0];
		List<string[]> rows = [["run", "pass rate", "change", "wins/ties/losses", "p", "paired"]];
		rows.Add([$"{baselineName} (baseline)", $"{baseline.PassRate:0%}", "", "", "", ""]);
		foreach (var (name, summary) in runs.Skip(1))
		{
			var c = Comparison.Compute(baseline, summary);
			rows.Add(
				c.Paired == 0
					? [name, $"{summary.PassRate:0%}", "n/a", "", "", "0"]
					: [
						name,
						$"{summary.PassRate:0%}",
						$"{c.MeanDelta:+0.0%;-0.0%;0.0%}",
						$"{c.Wins}/{c.Ties}/{c.Losses}",
						$"{c.PValue:0.####}",
						c.Paired.ToString(CultureInfo.InvariantCulture)
					]
			);
		}

		var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => r[i].Length)).ToArray();
		var sb = new StringBuilder();
		foreach (var row in rows)
			sb.AppendLine(string.Join("  ", row.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd());
		return sb.ToString();
	}
}
