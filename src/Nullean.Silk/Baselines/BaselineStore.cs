using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Baselines;

/// <summary>
/// The accepted baseline of a suite: what a person agreed the suite's scenarios do, kept in the repository beside the suite as one small
/// file per scenario (<c>&lt;scenario&gt;.json</c>, in a folder per arm for a suite with arms), the way a snapshot test keeps its verified
/// files. A file holds, per trial, whether it passed, which skills the agent loaded and what it cost, never a transcript, so it can be
/// reviewed in a diff and is safe to commit. <c>silk status</c> compares a run with it and <c>silk accept</c> writes it.
/// </summary>
public static class BaselineStore
{
	/// <summary>The manifest that marks a folder as an accepted baseline.</summary>
	public const string ManifestName = "baseline.json";

	/// <summary>Where the accepted baseline of the suite at <paramref name="suitePath"/> lives: a <c>.baseline</c> folder inside a suite folder, <c>name.silk.baseline</c> beside a suite file.</summary>
	/// <param name="suitePath">The suite folder or file, as given.</param>
	public static string FolderFor(string suitePath)
	{
		var trimmed = suitePath.TrimEnd('/', '\\');
		if (Directory.Exists(trimmed))
			return Path.Combine(trimmed, ".baseline");
		var name = Path.GetFileName(trimmed);
		var stem = name.EndsWith(".silk.yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".silk.yml", StringComparison.OrdinalIgnoreCase)
			? name[..^5]
			: Path.GetFileNameWithoutExtension(name);
		return Path.Combine(Path.GetDirectoryName(trimmed) ?? "", stem + ".baseline");
	}

	/// <summary>Whether <paramref name="folder"/> is an accepted baseline (it holds the manifest).</summary>
	public static bool IsBaseline(string folder) => File.Exists(Path.Combine(folder, ManifestName));

	/// <summary>The key of a scenario: <c>suite/scenario</c>, or <c>suite/arm/scenario</c> for a suite with arms.</summary>
	public static string Key(string suite, string? arm, string scenario) => arm is null ? $"{suite}/{scenario}" : $"{suite}/{arm}/{scenario}";

	/// <summary>The path of a scenario's file inside the baseline folder.</summary>
	public static string FileOf(string folder, string? arm, string scenario) =>
		arm is null ? Path.Combine(folder, scenario + ".json") : Path.Combine(folder, arm, scenario + ".json");

	/// <summary>Writes the trials of one scenario, and the manifest when the folder has none.</summary>
	/// <param name="folder">The baseline folder.</param>
	/// <param name="suite">The suite's name.</param>
	/// <param name="arm">The arm, or null.</param>
	/// <param name="scenario">The scenario's id.</param>
	/// <param name="trials">The scenario's trials, in order.</param>
	public static void Write(string folder, string suite, string? arm, string scenario, IReadOnlyList<TrialPoint> trials)
	{
		Directory.CreateDirectory(folder);
		var manifest = Path.Combine(folder, ManifestName);
		if (!File.Exists(manifest))
			File.WriteAllText(
				manifest,
				"{\n  \"suite\": " + JsonSerializer.Serialize(suite, BaselineJson.Default.String) + ",\n  \"format\": 1\n}\n",
				new UTF8Encoding(false)
			);
		var file = FileOf(folder, arm, scenario);
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllText(file, ToJson(scenario, trials), new UTF8Encoding(false));
	}

	/// <summary>One scenario's file: LF line endings, a line per trial, so a change is a line in a diff.</summary>
	public static string ToJson(string scenario, IReadOnlyList<TrialPoint> trials)
	{
		var sb = new StringBuilder();
		sb.Append("{\n  \"scenario\": ").Append(JsonSerializer.Serialize(scenario, BaselineJson.Default.String)).Append(",\n  \"trials\": [\n");
		for (var i = 0; i < trials.Count; i++)
		{
			var t = trials[i];
			sb.Append("    {\"pass\": ").Append(t.Pass ? "true" : "false");
			if (t.Activated is not null)
				sb
					.Append(", \"activated\": [")
					.Append(string.Join(", ", t.Activated.Select(a => JsonSerializer.Serialize(a, BaselineJson.Default.String))))
					.Append(']');
			if (t.Usage is { } u)
			{
				if (u.Turns is { } turns)
					sb.Append(", \"turns\": ").Append(turns.ToString(CultureInfo.InvariantCulture));
				if (u.InputTokens is { } input)
					sb.Append(", \"inputTokens\": ").Append(input.ToString(CultureInfo.InvariantCulture));
				if (u.OutputTokens is { } output)
					sb.Append(", \"outputTokens\": ").Append(output.ToString(CultureInfo.InvariantCulture));
				if (u.CostUsd is { } cost)
					sb.Append(", \"costUsd\": ").Append(cost.ToString("0.######", CultureInfo.InvariantCulture));
			}

			sb.Append('}').Append(i < trials.Count - 1 ? ",\n" : "\n");
		}

		return sb.Append("  ]\n}\n").ToString();
	}

	/// <summary>Reads every scenario of the baseline in <paramref name="folder"/>, by arm (null for none) and scenario id.</summary>
	/// <param name="folder">The baseline folder.</param>
	/// <param name="triggers">What a scenario says about skill activation, by scenario id, so a baseline is read against the suite as it is now.</param>
	/// <exception cref="FormatException">A file is not a baseline file.</exception>
	public static IReadOnlyDictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> Read(string folder, Func<string, string?> triggers)
	{
		Dictionary<(string?, string), IReadOnlyList<TrialPoint>> all = [];
		foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
		{
			if (Path.GetFileName(file) == ManifestName && Path.GetDirectoryName(file) == Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar))
				continue;
			var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
			if (relative == ManifestName)
				continue;
			var parts = relative.Split('/');
			if (parts[0] == Facts.FactStore.FolderName && parts.Length == 3)
				continue; // facts/<kind>/<subject>.json: kept by FactStore, beside the scenarios
			string? arm = parts.Length == 2 ? parts[0] : null;
			if (parts.Length > 2)
				throw new FormatException($"{file}: a baseline holds files, or a folder per arm of files, nothing deeper.");
			var id = Path.GetFileNameWithoutExtension(parts[^1]);
			all[(arm, id)] = FromJson(file, File.ReadAllText(file), id, triggers(id));
		}

		return all;
	}

	private static List<TrialPoint> FromJson(string file, string json, string id, string? triggers)
	{
		try
		{
			using var d = JsonDocument.Parse(json);
			List<TrialPoint> trials = [];
			var n = 0;
			foreach (var t in d.RootElement.GetProperty("trials").EnumerateArray())
			{
				n++;
				IReadOnlyList<string>? activated = t.TryGetProperty("activated", out var a) && a.ValueKind == JsonValueKind.Array
					? [.. a.EnumerateArray().Select(x => x.GetString() ?? "")]
					: null;

				long? Long(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;

				var turns = t.TryGetProperty("turns", out var tv) && tv.ValueKind == JsonValueKind.Number ? tv.GetInt32() : (int?)null;
				var cost = t.TryGetProperty("costUsd", out var cv) && cv.ValueKind == JsonValueKind.Number ? cv.GetDouble() : (double?)null;
				var input = Long("inputTokens");
				var output = Long("outputTokens");
				Usage? usage = turns is null && input is null && output is null && cost is null ? null : new Usage(input, output, null, cost, turns, null);
				trials.Add(new TrialPoint(id, n, t.GetProperty("pass").GetBoolean(), usage, triggers, activated));
			}

			return trials;
		}
		catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
		{
			throw new FormatException($"{file}: not a baseline file ({e.GetType().Name}).", e);
		}
	}

	/// <summary>Whether a key matches a pattern: the whole key, a suffix that starts at a <c>/</c>, or a glob with <c>*</c> inside one segment and <c>**</c> across segments.</summary>
	public static bool Matches(string pattern, string key)
	{
		var regex = "^" + Regex.Escape(pattern).Replace(@"\*\*", "\u0001").Replace(@"\*", "[^/]*").Replace("\u0001", ".*").Replace(@"\?", "[^/]") + "$";
		var compiled = new Regex(regex, RegexOptions.CultureInvariant);
		if (compiled.IsMatch(key))
			return true;
		for (var i = key.IndexOf('/', StringComparison.Ordinal); i >= 0; i = key.IndexOf('/', i + 1))
		{
			if (compiled.IsMatch(key[(i + 1)..]))
				return true;
		}

		return false;
	}

	/// <summary>How one scenario stands against its accepted baseline.</summary>
	public enum State
	{
		/// <summary>The run agrees with the baseline, within the noise.</summary>
		Unchanged,

		/// <summary>The run moved on an axis, in either direction.</summary>
		Changed,

		/// <summary>The scenario ran but has no baseline.</summary>
		New,

		/// <summary>A baseline exists for a scenario the suite no longer has.</summary>
		Orphan,
	}

	/// <summary>The standing of one scenario.</summary>
	/// <param name="Arm">The arm, or null.</param>
	/// <param name="Scenario">The scenario's id.</param>
	/// <param name="State">How it stands.</param>
	/// <param name="Axes">For a changed scenario, the axes that moved, with their rows (before → after).</param>
	public sealed record Standing(string? Arm, string Scenario, State State, IReadOnlyList<AxisStatus> Axes)
	{
		/// <summary>Whether it needs a person's decision: anything but unchanged.</summary>
		public bool Pending => State != State.Unchanged;
	}

	/// <summary>
	/// How far a rate must move before the baseline no longer holds: half, so one trial of three flipping is noise and two is not. An agent
	/// is not deterministic: asking whether the baseline is still true, rather than whether the numbers are identical, is what keeps a
	/// check on it from failing on luck. Cost is not part of the check (a handful of tokens moves by half from one run to the next); the
	/// pull request report shows it against main's baseline.
	/// </summary>
	public const double Tolerance = 0.5;

	/// <summary>
	/// Compares a run with the accepted baseline scenario by scenario: a pass rate, a trigger or false-trigger rate, or a reliability that
	/// moved by <see cref="Tolerance"/> or more. A scenario that is in the baseline and the suite but was not run (a partial run) is left alone.
	/// </summary>
	/// <param name="run">The run's trials by arm and scenario.</param>
	/// <param name="accepted">The accepted baseline.</param>
	/// <param name="suiteScenarios">The scenarios the suite has now, by arm (null for none): the baseline of any other is an orphan.</param>
	public static IReadOnlyList<Standing> Compare(
		IReadOnlyDictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> run,
		IReadOnlyDictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> accepted,
		IReadOnlySet<string> suiteScenarios
	)
	{
		List<Standing> all = [];
		foreach (var ((arm, scenario), now) in run.OrderBy(k => k.Key.Arm, StringComparer.Ordinal).ThenBy(k => k.Key.Scenario, StringComparer.Ordinal))
		{
			if (!accepted.TryGetValue((arm, scenario), out var before))
			{
				all.Add(new Standing(arm, scenario, State.New, []));
				continue;
			}

			var moved = AxisReport
				.Evaluate(now, before)
				.Where(a => a.Axis is "Trigger" or "Outcome" or "Reliability")
				.Select(a => a with { Rows = [.. a.Rows.Where(r => r.Direction != Direction.Same && Math.Abs(r.Delta) >= Tolerance - 1e-9)] })
				.Where(a => a.Rows.Count > 0)
				.ToList();
			all.Add(new Standing(arm, scenario, moved.Count == 0 ? State.Unchanged : State.Changed, moved));
		}

		foreach (var (arm, scenario) in accepted
			.Keys
			.Where(k => !suiteScenarios.Contains(k.Scenario))
			.OrderBy(k => k.Arm, StringComparer.Ordinal)
			.ThenBy(k => k.Scenario, StringComparer.Ordinal))
			all.Add(new Standing(arm, scenario, State.Orphan, []));
		return all;
	}
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class BaselineJson : System.Text.Json.Serialization.JsonSerializerContext;
