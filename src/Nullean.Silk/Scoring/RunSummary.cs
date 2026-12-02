using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Silk.Scoring;

/// <summary>The outcomes of every trial of one scenario.</summary>
/// <param name="Id">The scenario's id.</param>
/// <param name="Outcomes">One entry per trial: whether it passed (judge and checks).</param>
public sealed record ScenarioScore(string Id, IReadOnlyList<bool> Outcomes)
{
	/// <summary>Trials run.</summary>
	public int Trials => Outcomes.Count;

	/// <summary>Trials that passed.</summary>
	public int Passes => Outcomes.Count(o => o);

	/// <summary>The share of trials that passed.</summary>
	public double PassRate => Trials == 0 ? 0 : (double)Passes / Trials;
}

/// <summary>What a run scored, as saved in <c>results.json</c> and read back by <c>silk compare</c>.</summary>
/// <param name="Suite">The suite's name.</param>
/// <param name="Agent">The agent that ran.</param>
/// <param name="Scenarios">One score per scenario.</param>
public sealed record RunSummary(string Suite, string Agent, IReadOnlyList<ScenarioScore> Scenarios)
{
	/// <summary>The file name a run writes.</summary>
	public const string FileName = "results.json";

	/// <summary>The summary as JSON.</summary>
	public string ToJson() =>
		new JsonObject
		{
			["suite"] = Suite,
			["agent"] = Agent,
			["scenarios"] = new JsonArray([
				.. Scenarios.Select(
					s => (JsonNode)new JsonObject { ["id"] = s.Id, ["outcomes"] = new JsonArray([.. s.Outcomes.Select(o => JsonValue.Create(o))]), }
				)
			]),
		}.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

	/// <summary>Reads a summary written by <see cref="ToJson"/>.</summary>
	/// <param name="json">The JSON text.</param>
	/// <exception cref="FormatException">The text is not a summary.</exception>
	public static RunSummary FromJson(string json)
	{
		try
		{
			var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("not a JSON object.");
			var scenarios = (root["scenarios"] as JsonArray ?? throw new FormatException("no scenarios list."))
				.Select(n => n as JsonObject ?? throw new FormatException("a scenario must be an object."))
				.Select(
					o => new ScenarioScore(
						o["id"]?.GetValue<string>() ?? throw new FormatException("a scenario has no id."),
						[.. (o["outcomes"] as JsonArray ?? throw new FormatException("a scenario has no outcomes.")).Select(x => x!.GetValue<bool>())]
					)
				)
				.ToList();
			return new RunSummary(root["suite"]?.GetValue<string>() ?? "", root["agent"]?.GetValue<string>() ?? "", scenarios);
		}
		catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException)
		{
			throw new FormatException("not a results file: " + e.Message, e);
		}
	}

	/// <summary>The pass rate over every trial of every scenario.</summary>
	public double PassRate => Scenarios.Sum(s => s.Trials) == 0 ? 0 : (double)Scenarios.Sum(s => s.Passes) / Scenarios.Sum(s => s.Trials);

	/// <summary>A markdown table of the scores, with pass@n and pass^n per scenario when there is more than one trial.</summary>
	public string RenderTable()
	{
		var sb = new StringBuilder();
		var repeated = Scenarios.Any(s => s.Trials > 1);
		sb.AppendLine(repeated ? "| scenario | passed | pass@n | pass^n |" : "| scenario | passed |");
		sb.AppendLine(repeated ? "|---|---|---|---|" : "|---|---|");
		foreach (var s in Scenarios)
		{
			var cells = $"| {s.Id} | {s.Passes}/{s.Trials} |";
			sb.AppendLine(
				repeated && s.Trials > 0
					? string.Create(
						CultureInfo.InvariantCulture,
						$"{cells} {Statistics.PassAtK(s.Trials, s.Passes, s.Trials):0.##} | {Statistics.PassHatK(s.Trials, s.Passes, s.Trials):0.##} |"
					)
					: cells
			);
		}

		var total = Scenarios.Sum(s => s.Trials);
		if (total > 0)
		{
			var passes = Scenarios.Sum(s => s.Passes);
			var (low, high) = Statistics.Wilson(passes, total);
			sb.AppendLine();
			sb.AppendLine(
				string.Create(
					CultureInfo.InvariantCulture,
					$"Pass rate {passes}/{total} = {(double)passes / total:0%}, 95% Wilson interval {low:0%} to {high:0%}."
				)
			);
			if (repeated)
				sb.AppendLine(
					"The interval treats every trial as independent; trials of one scenario are not, so it is optimistic. pass@n: any of the n trials passed. pass^n: all n passed."
				);
		}

		return sb.ToString();
	}
}

/// <summary>A paired comparison of two runs, scenario by scenario, on pass rate.</summary>
/// <param name="Baseline">The baseline's label.</param>
/// <param name="Candidate">The candidate's label.</param>
/// <param name="Paired">Scenarios both runs scored.</param>
/// <param name="BaselineMean">The baseline's mean pass rate over the paired scenarios.</param>
/// <param name="CandidateMean">The candidate's mean pass rate over the paired scenarios.</param>
/// <param name="Wins">Scenarios the candidate passed more often.</param>
/// <param name="Ties">Scenarios with the same pass rate.</param>
/// <param name="Losses">Scenarios the candidate passed less often.</param>
/// <param name="PValue">The paired randomization test's two-sided p-value; null with nothing paired.</param>
/// <param name="Unpaired">Scenarios only one run had.</param>
/// <param name="Deltas">Each paired scenario's id and candidate minus baseline, largest change first.</param>
public sealed record Comparison(
	string Baseline,
	string Candidate,
	int Paired,
	double BaselineMean,
	double CandidateMean,
	int Wins,
	int Ties,
	int Losses,
	double? PValue,
	int Unpaired,
	IReadOnlyList<(string Id, double Delta)> Deltas
)
{
	/// <summary>Candidate mean minus baseline mean.</summary>
	public double MeanDelta => CandidateMean - BaselineMean;

	/// <summary>Compares two runs, pairing scenarios by id.</summary>
	/// <param name="baseline">The run to compare against.</param>
	/// <param name="candidate">The run being judged.</param>
	public static Comparison Compute(RunSummary baseline, RunSummary candidate)
	{
		const double eps = 1e-9;
		var byId = candidate.Scenarios.ToDictionary(s => s.Id, StringComparer.Ordinal);
		List<(string Id, double B, double C)> pairs = [];
		foreach (var b in baseline.Scenarios)
		{
			if (b.Trials > 0 && byId.TryGetValue(b.Id, out var c) && c.Trials > 0)
				pairs.Add((b.Id, b.PassRate, c.PassRate));
		}

		var unpaired = baseline.Scenarios.Count + candidate.Scenarios.Count - (2 * pairs.Count);
		var deltas = pairs.Select(p => p.C - p.B).ToList();
		return new Comparison(
			$"{baseline.Agent} {baseline.Suite}".Trim(),
			$"{candidate.Agent} {candidate.Suite}".Trim(),
			pairs.Count,
			pairs.Count == 0 ? 0 : pairs.Average(p => p.B),
			pairs.Count == 0 ? 0 : pairs.Average(p => p.C),
			deltas.Count(d => d > eps),
			deltas.Count(d => Math.Abs(d) <= eps),
			deltas.Count(d => d < -eps),
			pairs.Count == 0 ? null : Statistics.RandomizationTest(deltas),
			unpaired,
			[
				.. pairs
					.Select(p => (p.Id, p.C - p.B))
					.Where(d => Math.Abs(d.Item2) > eps)
					.OrderByDescending(d => Math.Abs(d.Item2))
					.ThenBy(d => d.Id, StringComparer.Ordinal)
			]
		);
	}

	/// <summary>The comparison as text.</summary>
	public string Render()
	{
		var sb = new StringBuilder();
		sb.AppendLine(CultureInfo.InvariantCulture, $"baseline:  {Baseline}");
		sb.AppendLine(CultureInfo.InvariantCulture, $"candidate: {Candidate}");
		sb.AppendLine(CultureInfo.InvariantCulture, $"{Paired} scenarios paired ({Unpaired} unpaired).");
		if (Paired == 0)
			return sb.ToString();
		sb.AppendLine(CultureInfo.InvariantCulture, $"mean pass rate {BaselineMean:0%} -> {CandidateMean:0%} ({MeanDelta:+0.0%;-0.0%;0.0%})");
		sb.AppendLine(CultureInfo.InvariantCulture, $"wins {Wins}, ties {Ties}, losses {Losses}; paired randomization test p = {PValue:0.####}");
		if (Paired < 5)
			sb.AppendLine("Fewer than 5 pairs: the test cannot reach significance, read the per-scenario changes instead.");
		foreach (var (id, delta) in Deltas)
			sb.AppendLine(CultureInfo.InvariantCulture, $"  {delta:+0%;-0%}  {id}");
		return sb.ToString();
	}
}
