using System.Text.Json.Nodes;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Running;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Cli;

/// <summary>Exit codes shared by every command.</summary>
internal static class ExitCode
{
	public const int Ok = 0;

	/// <summary>A scenario failed.</summary>
	public const int Failed = 1;

	/// <summary>Bad usage, or a suite file that is not valid.</summary>
	public const int Usage = 2;

	/// <summary>A file could not be written, or an agent run itself failed (not started, timed out, no result).</summary>
	public const int Io = 3;
}

/// <summary>Which judge grades, as chosen on the command line.</summary>
/// <param name="Kind"><c>cli</c> (a <c>claude -p</c> call), <c>anthropic</c> or <c>openai</c> (an API).</param>
/// <param name="Model">The model for an API judge; null for the judge's default.</param>
/// <param name="CacheDirectory">Where verdicts are remembered, or null for no cache.</param>
internal sealed record JudgeChoice(string Kind, string? Model, string? CacheDirectory);

/// <summary>The commands, with their inputs and outputs injected so tests can drive them.</summary>
internal sealed class SilkCli(
	TextWriter output,
	TextWriter error,
	string currentDirectory,
	Func<string, string?> environment,
	Func<string, IAgentRunner?> createAgent,
	Func<JudgeChoice, IJudge> createJudge
)
{
	/// <summary>Lists a suite's scenarios.</summary>
	public int List(string suitePath)
	{
		if (!TryLoad(suitePath, out var suite, out _))
			return ExitCode.Usage;
		foreach (var scenario in suite.Scenarios)
			output.WriteLine($"{scenario.Id,-40}{scenario.Checks.Count} checks");
		return ExitCode.Ok;
	}

	/// <summary>Runs a suite's scenarios against an agent, grades them, and writes the report and raw transcripts.</summary>
	public async Task<int> RunAsync(
		string suitePath,
		string agentName,
		string? scenarioId,
		string? outputDirectory,
		JudgeChoice judge,
		int? trials,
		CancellationToken cancellationToken
	)
	{
		if (!TryLoad(suitePath, out var suite, out var suiteDirectory))
			return ExitCode.Usage;
		var agent = createAgent(agentName);
		if (agent is null)
		{
			error.WriteLine($"unknown agent '{agentName}'.");
			return ExitCode.Usage;
		}

		var scenarios = suite.Scenarios.Where(s => scenarioId is null || s.Id == scenarioId).ToList();
		if (scenarios.Count == 0)
		{
			error.WriteLine($"no scenario named '{scenarioId}'; see 'silk list {suitePath}'.");
			return ExitCode.Usage;
		}

		if (!TryCreateJudge(judge, out var judgeImplementation))
			return ExitCode.Usage;
		var trialCount = trials ?? suite.Trials;
		if (trialCount < 1)
		{
			error.WriteLine("--trials must be at least 1.");
			return ExitCode.Usage;
		}

		var runner = new TrialRunner(agent, judgeImplementation, environment, output);
		List<ScenarioResult> results = [];
		foreach (var scenario in scenarios)
		{
			for (var trial = 1; trial <= trialCount; trial++)
			{
				output.WriteLine(trialCount == 1 ? $"=== {scenario.Id} ===" : $"=== {scenario.Id} (trial {trial}/{trialCount}) ===");
				var result = (await runner.RunAsync(suite, suiteDirectory, scenario, cancellationToken).ConfigureAwait(false)) with { Trial = trial };
				results.Add(result);
				if (result.StructuralViolations.Count > 0)
					output.WriteLine($"  structural violation(s): {string.Join("; ", result.StructuralViolations)}");
				output.WriteLine($"  {(result.Pass ? "PASS" : "FAIL")}: {result.Verdict.Reasons}");
			}
		}

		var directory = outputDirectory ?? Path.Combine(currentDirectory, ".silk", "runs", $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}");
		try
		{
			Directory.CreateDirectory(directory);
			foreach (var result in results)
			{
				var stem = trialCount == 1 ? result.ScenarioId : $"{result.ScenarioId}.t{result.Trial}";
				File.WriteAllText(Path.Combine(directory, stem + ".transcript.jsonl"), result.Transcript.RawOutput);
				File.WriteAllText(Path.Combine(directory, stem + TrialSuffix), TrialFile(agent.Name, result));
			}

			await File.WriteAllTextAsync(
				Path.Combine(directory, RunSummary.FileName),
				Report.Summarize(suite.Name, agent.Name, results).ToJson(),
				cancellationToken
			).ConfigureAwait(false);

			await File.WriteAllTextAsync(
				Path.Combine(directory, "report.md"),
				Report.Render(suite.Name, agent.Name, results),
				cancellationToken
			).ConfigureAwait(false);
		}
		catch (IOException e)
		{
			error.WriteLine($"could not write the report to {directory}: {e.Message}");
			return ExitCode.Io;
		}

		output.WriteLine();
		output.WriteLine($"{results.Count(r => r.Pass)}/{results.Count} passed. Report: {Path.Combine(directory, "report.md")}");
		if (trialCount > 1)
			output.WriteLine(Report.Summarize(suite.Name, agent.Name, results).RenderTable());
		if (results.Any(r => r.Transcript.RunFailed && r.Transcript.FinalAnswer is null))
			return ExitCode.Io;
		return results.All(r => r.Pass) ? ExitCode.Ok : ExitCode.Failed;
	}

	private const string TrialSuffix = ".trial.json";

	/// <summary>The saved trials of a scenario: <c>id.trial.json</c> for a single trial, <c>id.t1.trial.json</c>, <c>id.t2.trial.json</c>... for several.</summary>
	private static List<(int Trial, string File)> TrialFiles(string directory, string id)
	{
		var pattern = new System.Text.RegularExpressions.Regex(
			"^" + System.Text.RegularExpressions.Regex.Escape(id) + @"(\.t(?<n>\d+))?\.trial\.json$",
			System.Text.RegularExpressions.RegexOptions.CultureInvariant
		);
		List<(int, string)> files = [];
		foreach (var path in Directory.GetFiles(directory, id + "*" + TrialSuffix))
		{
			if (pattern.Match(Path.GetFileName(path)) is { Success: true } m)
				files.Add((m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture) : 1, path));
		}

		return [.. files.OrderBy(f => f.Item1)];
	}

	/// <summary>
	/// Compares two runs scenario by scenario on pass rate (a run folder, or a results file) with a paired randomization test.
	/// With a <paramref name="maxRegression"/>, exits 1 when the candidate's mean pass rate fell by more than that much.
	/// </summary>
	public int Compare(string baselinePath, string candidatePath, double? maxRegression)
	{
		if (!TryReadSummary(baselinePath, out var baseline) || !TryReadSummary(candidatePath, out var candidate))
			return ExitCode.Usage;
		var comparison = Comparison.Compute(baseline, candidate);
		output.Write(comparison.Render());
		if (comparison.Paired == 0)
		{
			error.WriteLine("no scenario appears in both runs.");
			return ExitCode.Usage;
		}

		if (maxRegression is { } allowed && comparison.MeanDelta < -allowed - 1e-9)
		{
			output.WriteLine($"FAIL: the mean pass rate fell by {-comparison.MeanDelta:0%}, more than the allowed {allowed:0%}.");
			return ExitCode.Failed;
		}

		return ExitCode.Ok;
	}

	private bool TryReadSummary(string path, out RunSummary summary)
	{
		summary = null!;
		var full = Path.GetFullPath(path, currentDirectory);
		if (Directory.Exists(full))
			full = Path.Combine(full, RunSummary.FileName);
		try
		{
			summary = RunSummary.FromJson(File.ReadAllText(full));
			return true;
		}
		catch (Exception e) when (e is FormatException or IOException)
		{
			error.WriteLine($"{full}: {e.Message}");
			return false;
		}
	}

	private static string TrialFile(string agent, ScenarioResult result) =>
		new JsonObject
		{
			["scenario"] = result.ScenarioId,
			["agent"] = agent,
			["prompt"] = result.Prompt,
			["transcript"] = TranscriptJson.ToJson(result.Transcript),
		}.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

	/// <summary>
	/// Grades a saved run again with the suite's current criteria, checks and judge, without running any agent. The original report
	/// is left alone; the new one is written beside it.
	/// </summary>
	public async Task<int> GradeAsync(
		string suitePath,
		string runDirectory,
		string? scenarioId,
		string? outputPath,
		JudgeChoice judge,
		CancellationToken cancellationToken
	)
	{
		if (!TryLoad(suitePath, out var suite, out _))
			return ExitCode.Usage;
		var directory = Path.GetFullPath(runDirectory, currentDirectory);
		if (!Directory.Exists(directory))
		{
			error.WriteLine($"no such run folder: {directory}");
			return ExitCode.Usage;
		}

		if (!TryCreateJudge(judge, out var judgeImplementation))
			return ExitCode.Usage;
		List<ScenarioResult> results = [];
		string? agentName = null;
		foreach (var scenario in suite.Scenarios.Where(s => scenarioId is null || s.Id == scenarioId))
		{
			var files = TrialFiles(directory, scenario.Id);
			if (files.Count == 0)
			{
				output.WriteLine($"=== {scenario.Id} === skipped: no {scenario.Id}{TrialSuffix} in the run folder");
				continue;
			}

			foreach (var (trial, file) in files)
			{
				string prompt;
				Transcript transcript;
				try
				{
					var root = JsonNode.Parse(await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)) as JsonObject ??
						throw new FormatException("not a JSON object.");
					agentName ??= root["agent"]?.GetValue<string>();
					prompt = root["prompt"]?.GetValue<string>() ?? throw new FormatException("no prompt.");
					transcript = TranscriptJson.FromJson(root["transcript"]);
				}
				catch (Exception e) when (e is FormatException or IOException or System.Text.Json.JsonException or InvalidOperationException)
				{
					error.WriteLine($"{file}: {e.Message}");
					return ExitCode.Io;
				}

				output.WriteLine(files.Count == 1 ? $"=== {scenario.Id} ===" : $"=== {scenario.Id} (trial {trial}) ===");
				var verdict = await judgeImplementation.GradeAsync(new JudgeRequest(prompt, scenario.Criteria), transcript, cancellationToken).ConfigureAwait(
					false
				);
				var result = new ScenarioResult(scenario.Id, prompt, transcript, verdict, Checking.StructuralCheck.Violations(scenario, transcript), trial);
				results.Add(result);
				output.WriteLine($"  {(result.Pass ? "PASS" : "FAIL")}: {result.Verdict.Reasons}");
			}
		}

		if (results.Count == 0)
		{
			error.WriteLine("no saved scenario in the run folder matches the suite.");
			return ExitCode.Usage;
		}

		var target = outputPath is null ? Path.Combine(directory, "report.regrade.md") : Path.GetFullPath(outputPath, currentDirectory);
		try
		{
			await File.WriteAllTextAsync(target, Report.Render(suite.Name, agentName ?? "unknown", results), cancellationToken).ConfigureAwait(false);
			await File.WriteAllTextAsync(
				Path.Combine(Path.GetDirectoryName(target) ?? directory, "results.regrade.json"),
				Report.Summarize(suite.Name, agentName ?? "unknown", results).ToJson(),
				cancellationToken
			).ConfigureAwait(false);
		}
		catch (IOException e)
		{
			error.WriteLine($"could not write the report to {target}: {e.Message}");
			return ExitCode.Io;
		}

		if (judgeImplementation is CachedJudge { Hits: > 0 } cached)
			output.WriteLine($"  {cached.Hits} verdict(s) came from the judge cache.");
		output.WriteLine();
		output.WriteLine($"{results.Count(r => r.Pass)}/{results.Count} passed. Report: {target}");
		return results.All(r => r.Pass) ? ExitCode.Ok : ExitCode.Failed;
	}

	private bool TryCreateJudge(JudgeChoice choice, out IJudge judge)
	{
		try
		{
			judge = createJudge(choice);
			return true;
		}
		catch (InvalidOperationException e)
		{
			error.WriteLine(e.Message);
			judge = null!;
			return false;
		}
	}

	private bool TryLoad(string suitePath, out Suite suite, out string directory)
	{
		suite = null!;
		directory = Path.GetDirectoryName(Path.GetFullPath(suitePath, currentDirectory)) ?? currentDirectory;
		try
		{
			suite = SuiteLoader.Load(Path.GetFullPath(suitePath, currentDirectory));
			return true;
		}
		catch (Exception e) when (e is FormatException or IOException)
		{
			error.WriteLine(e.Message);
			return false;
		}
	}
}
