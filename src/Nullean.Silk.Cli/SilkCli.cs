using System.Text.Json.Nodes;
using Nullean.Silk.Baselines;
using Nullean.Silk.Facts;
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
internal sealed partial class SilkCli(
	TextWriter output,
	TextWriter error,
	string currentDirectory,
	Func<string, string?> environment,
	Func<string, IAgentRunner?> createAgent,
	Func<JudgeChoice, IJudge> createJudge,
	Func<JudgeChoice, SimulatorSpec?, IUserSimulator>? createSimulator = null,
	Func<JudgeChoice, int, IChatClient>? createChat = null,
	Func<HttpMessageHandler>? createLinkHandler = null,
	Func<HttpMessageHandler>? createPublishHandler = null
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
		CancellationToken cancellationToken,
		string? arm = null,
		double? maxCostUsd = null,
		string? junitPath = null,
		string? agentModel = null,
		string? prArtifact = null,
		string? baseline = null,
		string? baselineArmName = null,
		string? split = null
	)
	{
		if (!TryLoad(suitePath, out var suite, out var suiteDirectory))
			return ExitCode.Usage;
		// checked before any agent runs: a run that spends real calls must not find out afterwards that its baseline is unreadable
		if (!TryCheckBaseline(suite, prArtifact, baseline))
			return ExitCode.Usage;
		if (agentModel is not null && string.IsNullOrWhiteSpace(agentModel))
		{
			error.WriteLine("--agent-model is empty; name a model or leave the option out.");
			return ExitCode.Usage;
		}

		var agent = createAgent(agentName);
		if (agent is null)
		{
			error.WriteLine($"unknown agent '{agentName}'.");
			return ExitCode.Usage;
		}

		if (!TryReadSplits(split, out var splits))
			return ExitCode.Usage;
		var scenarios = suite.Scenarios.Where(s => scenarioId is null ? SplitRuns(s, splits) : s.Id == scenarioId || s.Group == scenarioId).ToList();
		if (scenarioId is null && suite.Scenarios.Count(s => !SplitRuns(s, splits)) is > 0 and var skipped)
		{
			output.WriteLine(
				splits is null
					? $"skipped {skipped} holdout scenario(s): they run only when asked (--split holdout)."
					: $"skipped {skipped} scenario(s) outside --split {split}."
			);
		}
		if (scenarios.Count == 0)
		{
			error.WriteLine($"no scenario named '{scenarioId}'; see 'silk list {suitePath}'.");
			return ExitCode.Usage;
		}

		if (!TryCreateJudge(judge, out var judgeImplementation))
			return ExitCode.Usage;
		if (trials < 1)
		{
			error.WriteLine("--trials must be at least 1.");
			return ExitCode.Usage;
		}

		// --trials beats a scenario's own count, which beats the suite's.
		var trialCounts = scenarios.ToDictionary(s => s.Id, s => trials ?? s.Trials ?? suite.Trials, StringComparer.Ordinal);

		// no arms: one run with the suite's skills. Arms: --arm picks one, otherwise every arm runs into its own folder.
		List<(string? Name, ArmSpec Spec)> arms = [];
		var suiteArms = suite.Arms ?? new Dictionary<string, ArmSpec>();
		if (arm is not null)
		{
			if (!suiteArms.TryGetValue(arm, out var chosen))
			{
				error.WriteLine($"no arm named '{arm}'; the suite has {(suiteArms.Count == 0 ? "none" : string.Join(", ", suiteArms.Keys))}.");
				return ExitCode.Usage;
			}

			arms.Add((arm, chosen));
		}
		else if (suiteArms.Count > 0)
			arms.AddRange(suiteArms.Select(a => ((string?)a.Key, a.Value)));
		else
			arms.Add((null, new ArmSpec(suite.Skills ?? [])));

		// an arm may run another agent CLI: resolved before anything runs, so a typo costs nothing
		Dictionary<string, IAgentRunner> armAgents = [];
		foreach (var (armName, spec) in arms)
		{
			if (armName is null || spec.Agent is null)
				continue;
			if (createAgent(spec.Agent) is not { } armAgent)
			{
				error.WriteLine($"arm '{armName}' names an unknown agent '{spec.Agent}'.");
				return ExitCode.Usage;
			}

			armAgents[armName] = armAgent;
		}

		var baselineArm = baselineArmName ?? suite.Baseline ?? arms[0].Name;
		if (baselineArmName is not null && !arms.Any(a => a.Name == baselineArmName))
		{
			error.WriteLine($"--baseline-arm '{baselineArmName}' is not among the arms that run ({string.Join(", ", arms.Select(a => a.Name))}).");
			return ExitCode.Usage;
		}

		IUserSimulator? simulator = null;
		if (scenarios.Any(s => s.Conversation is not null))
		{
			try
			{
				simulator = (createSimulator ?? throw new InvalidOperationException("this build has no simulated user.")).Invoke(judge, suite.Simulator);
			}
			catch (InvalidOperationException e)
			{
				error.WriteLine(e.Message);
				return ExitCode.Usage;
			}
		}

		var baseDirectory = outputDirectory ?? Path.Combine(currentDirectory, ".silk", "runs", $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}");
		var runner = new TrialRunner(agent, judgeImplementation, environment, output, simulator: simulator);
		List<(string? Name, List<ScenarioResult> Results, string Directory, string Agent)> done = [];
		double spent = 0;
		var warnedNoCost = false;
		var capped = false;
		foreach (var (armName, armSpec) in arms)
		{
			if (capped)
				break;
			var armAgent = armName is not null && armAgents.TryGetValue(armName, out var other) ? other : agent;
			var armSuite = armSpec.Mcp is null ? suite : suite with { Mcp = armSpec.Mcp };
			var armModel = armSpec.Model ?? agentModel?.Trim();
			var armRunner = armAgent == agent ? runner : new TrialRunner(armAgent, judgeImplementation, environment, output, simulator: simulator);
			if (armName is not null)
				output.WriteLine($"##### arm {armName} #####");
			List<ScenarioResult> results = [];
			foreach (var scenario in scenarios)
			{
				var trialCount = trialCounts[scenario.Id];
				for (var trial = 1; trial <= trialCount; trial++)
				{
					output.WriteLine(trialCount == 1 ? $"=== {scenario.Id} ===" : $"=== {scenario.Id} (trial {trial}/{trialCount}) ===");
					var result = (await armRunner.RunAsync(armSuite, suiteDirectory, scenario, cancellationToken, armSpec.Skills, armModel).ConfigureAwait(
						false
					)) with
					{ Trial = trial };
					results.Add(result);
					if (result.StructuralViolations.Count > 0)
						output.WriteLine($"  structural violation(s): {string.Join("; ", result.StructuralViolations)}");
					if (result.OutcomeViolations is { Count: > 0 } outcomeViolations)
						output.WriteLine($"  outcome violation(s): {string.Join("; ", outcomeViolations)}");
					output.WriteLine($"  {(result.Pass ? "PASS" : "FAIL")}: {result.Verdict.Reasons}");
					if (result.Transcript.Usage?.CostUsd is { } cost)
						spent += cost;
					else if (maxCostUsd is not null && !warnedNoCost)
					{
						warnedNoCost = true;
						output.WriteLine(
							$"  note: {armAgent.Name} reported no cost for this run (name a priced model with --agent-model to get an estimate), so --max-cost-usd cannot count its runs."
						);
					}

					if (maxCostUsd is { } cap && spent > cap)
					{
						capped = true;
						output.WriteLine($"  stopping: spent ${spent:0.0000}, over the --max-cost-usd cap of ${cap}; the remaining trials were not run.");
						break;
					}
				}

				if (capped)
					break;
			}

			var directory = arms.Count > 1 && armName is not null ? Path.Combine(baseDirectory, armName) : baseDirectory;
			try
			{
				Directory.CreateDirectory(directory);
				foreach (var result in results)
				{
					var stem = trialCounts[result.ScenarioId] == 1 ? result.ScenarioId : $"{result.ScenarioId}.t{result.Trial}";
					File.WriteAllText(Path.Combine(directory, stem + ".transcript.jsonl"), result.Transcript.RawOutput);
					File.WriteAllText(Path.Combine(directory, stem + TrialSuffix), TrialFile(armAgent.Name, result));
				}

				await File.WriteAllTextAsync(
					Path.Combine(directory, RunSummary.FileName),
					Report.Summarize(suite.Name, armAgent.Name, results).ToJson(),
					cancellationToken
				).ConfigureAwait(false);

				await File.WriteAllTextAsync(
					Path.Combine(directory, "report.md"),
					Report.Render(suite.Name, armAgent.Name, results, suite.SkillNames, scenarios, UpliftByActivation.Compute(results, ArmSkillNames(armSpec))),
					cancellationToken
				).ConfigureAwait(false);
			}
			catch (IOException e)
			{
				error.WriteLine($"could not write the report to {directory}: {e.Message}");
				return ExitCode.Io;
			}

			done.Add((armName, results, directory, armAgent.Name));
			output.WriteLine();
			output.WriteLine(
				$"{(armName is null ? "" : armName + ": ")}{results.Count(r => r.Pass)}/{results.Count} passed. Report: {Path.Combine(directory, "report.md")}"
			);
			if (trialCounts.Values.Any(count => count > 1))
				output.WriteLine(Report.Summarize(suite.Name, armAgent.Name, results).RenderTable());
			var armSummary = Report.Summarize(suite.Name, armAgent.Name, results);
			output.Write(Robustness.RenderVariants(scenarios, armSummary));
			output.Write(Robustness.RenderSplits(scenarios, armSummary));
			if (UpliftByActivation.Compute(results, ArmSkillNames(armSpec)) is { } byActivation)
				output.Write(byActivation.Render());
		}

		// the baseline arm first, then the others in suite order; a capped run may have stopped before the baseline arm ran
		var ordered = done.OrderBy(d => d.Name == baselineArm ? 0 : 1).ToList();
		if (ordered.Count > 1 && ordered[0].Name == baselineArm)
		{
			var first = ordered[0];
			foreach (var other in ordered.Skip(1))
			{
				output.WriteLine();
				output.WriteLine($"{first.Name} vs {other.Name}:");
				output.Write(
					Comparison.Compute(
						Report.Summarize(suite.Name, first.Agent, first.Results),
						Report.Summarize(suite.Name, other.Agent, other.Results)
					).Render()
				);
				if (ArmSignal.PassedInBoth(first.Results, other.Results) is { Count: > 0 } quiet)
				{
					output.WriteLine("Passed in every trial of both arms, so they say nothing about the difference (consider dropping them):");
					foreach (var criterion in quiet)
						output.WriteLine($"  {criterion}");
				}
			}

			if (ordered.Count > 2)
			{
				output.WriteLine();
				output.Write(ComparisonTable.Render([.. ordered.Select(d => (d.Name ?? "", Report.Summarize(suite.Name, d.Agent, d.Results)))]));
			}
		}

		if (
			await EmitReportsAsync(
				suitePath,
				suite,
				agent.Name,
				[.. ordered.Select(d => (d.Name, (IReadOnlyList<ScenarioResult>)d.Results))],
				junitPath,
				prArtifact,
				baseline,
				baseDirectory
			).ConfigureAwait(false) is var emitted && emitted != ExitCode.Ok
		)
			return emitted;
		var all = done.SelectMany(d => d.Results).ToList();
		if (capped)
			return ExitCode.Failed;
		if (all.Any(r => r.Transcript.RunFailed && r.Transcript.FinalAnswer is null))
			return ExitCode.Io;
		return all.All(r => r.Pass) ? ExitCode.Ok : ExitCode.Failed;
	}

	private const string TrialSuffix = ".trial.json";

	private static List<string> ArmSkillNames(ArmSpec arm) => [.. arm.Skills.Select(Suite.SkillName).Distinct(StringComparer.Ordinal)];

	/// <summary>Reads <c>--split</c>: a comma-separated list of splits, or null for the default (everything but the holdout).</summary>
	private bool TryReadSplits(string? split, out IReadOnlyList<string>? splits)
	{
		splits = null;
		if (split is null)
			return true;
		var names = split.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (names.Length == 0 || names.FirstOrDefault(n => !Scenario.Splits.Contains(n)) is { } bad)
		{
			error.WriteLine(
				names.Length == 0
					? $"--split names no split; use {string.Join(", ", Scenario.Splits)}, separated by commas."
					: $"--split '{names.First(n => !Scenario.Splits.Contains(n))}' is not a split; use {string.Join(", ", Scenario.Splits)}."
			);
			return false;
		}

		splits = names;
		return true;
	}

	/// <summary>Whether a scenario runs under <c>--split</c>: with none, everything but the holdout; with some, the scenarios in them.</summary>
	private static bool SplitRuns(Scenario scenario, IReadOnlyList<string>? splits) =>
		splits is null ? scenario.Split != "holdout" : scenario.Split is { } own && splits.Contains(own);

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

	/// <summary>Compares one candidate with a baseline. See <see cref="Compare(string, IReadOnlyList{string}, double?)"/>.</summary>
	public int Compare(string baselinePath, string candidatePath, double? maxRegression) => Compare(baselinePath, [candidatePath], maxRegression);

	/// <summary>
	/// Compares each candidate run with the baseline scenario by scenario on pass rate (a run folder, or a results file) with a paired
	/// randomization test; several candidates also get one table. With a <paramref name="maxRegression"/>, exits 1 when any candidate's
	/// mean pass rate fell by more than that much.
	/// </summary>
	public int Compare(string baselinePath, IReadOnlyList<string> candidatePaths, double? maxRegression)
	{
		if (candidatePaths.Count == 0)
		{
			error.WriteLine("name at least one candidate run.");
			return ExitCode.Usage;
		}

		if (!TryReadSummary(baselinePath, out var baseline))
			return ExitCode.Usage;
		List<(string Name, RunSummary Summary)> runs = [(Path.GetFileName(Path.GetFullPath(baselinePath, currentDirectory)), baseline)];
		foreach (var path in candidatePaths)
		{
			if (!TryReadSummary(path, out var candidate))
				return ExitCode.Usage;
			runs.Add((Path.GetFileName(Path.GetFullPath(path, currentDirectory)), candidate));
		}

		var failed = false;
		foreach (var (name, candidate) in runs.Skip(1))
		{
			var comparison = Comparison.Compute(baseline, candidate);
			if (candidatePaths.Count > 1)
				output.WriteLine($"{runs[0].Name} vs {name}:");
			output.Write(comparison.Render());
			if (comparison.Paired == 0)
			{
				error.WriteLine($"no scenario appears in both {runs[0].Name} and {name}.");
				return ExitCode.Usage;
			}

			if (maxRegression is { } allowed && comparison.MeanDelta < -allowed - 1e-9)
			{
				output.WriteLine(
					$"FAIL: the mean pass rate fell by {-comparison.MeanDelta:0%}{(candidatePaths.Count > 1 ? $" in {name}" : "")}, more than the allowed {allowed:0%}."
				);
				failed = true;
			}
		}

		if (candidatePaths.Count > 1)
		{
			output.WriteLine();
			output.Write(ComparisonTable.Render(runs));
		}

		return failed ? ExitCode.Failed : ExitCode.Ok;
	}

	/// <summary>
	/// Shows pass rate and cost over stored runs, in the order given (a folder holding run folders, or a glob, in name order, which is
	/// time order for the timestamped folders <c>silk run</c> writes).
	/// </summary>
	/// <param name="paths">Run folders, results files, folders of run folders, or globs of them (<c>*</c> and <c>?</c> in the last segment).</param>
	public int Trend(IReadOnlyList<string> paths)
	{
		List<string> runs = [];
		foreach (var path in paths)
		{
			var full = Path.GetFullPath(path, currentDirectory);
			if (full.AsSpan(Path.GetFileName(full).Length == 0 ? 0 : full.Length - Path.GetFileName(full).Length).IndexOfAny('*', '?') >= 0)
			{
				var directory = Path.GetDirectoryName(full);
				if (directory is null || !Directory.Exists(directory))
				{
					error.WriteLine($"{path}: no such folder.");
					return ExitCode.Usage;
				}

				runs.AddRange(Directory.GetFileSystemEntries(directory, Path.GetFileName(full)).OrderBy(p => p, StringComparer.Ordinal));
			}
			else if (Directory.Exists(full) && !File.Exists(Path.Combine(full, RunSummary.FileName)))
				runs.AddRange(
					Directory.GetDirectories(full).Where(d => File.Exists(Path.Combine(d, RunSummary.FileName))).OrderBy(p => p, StringComparer.Ordinal)
				);
			else
				runs.Add(full);
		}

		if (runs.Count == 0)
		{
			error.WriteLine("no runs found; name run folders (each holds a results.json) or a folder of them.");
			return ExitCode.Usage;
		}

		List<TrendPoint> points = [];
		foreach (var run in runs)
		{
			if (!TryReadSummary(run, out var summary))
				return ExitCode.Usage;
			var folder = Directory.Exists(run) ? run : Path.GetDirectoryName(run)!;
			double? cost = null;
			var costed = 0;
			var trials = 0;
			var estimated = false;
			foreach (var file in Directory.GetFiles(folder, "*" + TrialSuffix))
			{
				trials++;
				try
				{
					var usage = (JsonNode.Parse(File.ReadAllText(file)) as JsonObject)?["transcript"]?["usage"];
					if (usage?["costUsd"] is { } c)
					{
						cost = (cost ?? 0) + c.GetValue<double>();
						costed++;
						estimated |= usage["costEstimated"]?.GetValue<bool>() ?? false;
					}
				}
				catch (Exception e) when (e is System.Text.Json.JsonException or IOException or InvalidOperationException or FormatException)
				{
					error.WriteLine($"{file}: {e.Message}");
					return ExitCode.Usage;
				}
			}

			points.Add(new TrendPoint(Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)), summary, cost, costed, trials, estimated));
		}

		output.Write(Nullean.Silk.Scoring.Trend.Render(points));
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
			["outcomeViolations"] = result.OutcomeViolations is null
				? null
				: new JsonArray([.. result.OutcomeViolations.Select(v => (JsonNode?)JsonValue.Create(v))]),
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
		CancellationToken cancellationToken,
		string? junitPath = null,
		string? prArtifact = null,
		string? baseline = null
	)
	{
		if (!TryLoad(suitePath, out var suite, out var gradeDirectory))
			return ExitCode.Usage;
		if (!TryCheckBaseline(suite, prArtifact, baseline))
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
		// measured once, and only if a scenario asks for it, since it starts the suite's servers
		var regradeDefinitions = new Lazy<Task<Checking.DefinitionSizes>>(
			() => Checking.DefinitionSizes.MeasureAsync(suite.Mcp, gradeDirectory, environment, cancellationToken: cancellationToken)
		);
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
				List<string>? outcome = null;
				try
				{
					var root = JsonNode.Parse(await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)) as JsonObject ??
						throw new FormatException("not a JSON object.");
					agentName ??= root["agent"]?.GetValue<string>();
					prompt = root["prompt"]?.GetValue<string>() ?? throw new FormatException("no prompt.");
					transcript = TranscriptJson.FromJson(root["transcript"]);
					// an outcome check needs the agent's workspace, which is gone, so grading again keeps what the run recorded
					if (root["outcomeViolations"] is JsonArray recorded)
						outcome = [.. recorded.Select(n => n!.GetValue<string>())];
					else if (scenario.Checks.OfType<OutcomeCheck>().Any())
						outcome = ["outcome checks were not recorded in this saved run, so they cannot be re-checked"];
				}
				catch (Exception e) when (e is FormatException or IOException or System.Text.Json.JsonException or InvalidOperationException)
				{
					error.WriteLine($"{file}: {e.Message}");
					return ExitCode.Io;
				}

				output.WriteLine(files.Count == 1 ? $"=== {scenario.Id} ===" : $"=== {scenario.Id} (trial {trial}) ===");
				// a conversation's task text comes from the suite as it is now, so an edited goal applies when grading again
				if (scenario.Conversation is { } conversation)
					prompt = ConversationDriver.JudgePrompt(conversation);
				var verdict = scenario.Criteria.Count == 0
					? Verdict.NotJudged
					: await judgeImplementation.GradeAsync(new JudgeRequest(prompt, scenario.Criteria), transcript, cancellationToken).ConfigureAwait(false);
				var result = new ScenarioResult(
					scenario.Id,
					prompt,
					transcript,
					verdict,
					Checking.StructuralCheck.Violations(
						scenario,
						transcript,
						suite.SkillNames,
						scenario.Checks.OfType<NoSecretLeakCheck>().FirstOrDefault() is { } leak
							? new Checking.SecretContext(Checking.SecretScan.ValuesFor(suite, leak, environment), null)
							: null,
						scenario.Checks.OfType<MaxDefinitionTokensCheck>().Any() ? await regradeDefinitions.Value.ConfigureAwait(false) : null
					),
					trial,
					outcome
				);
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
			await File.WriteAllTextAsync(
				target,
				Report.Render(suite.Name, agentName ?? "unknown", results, suite.SkillNames),
				cancellationToken
			).ConfigureAwait(false);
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
		if (
			await EmitReportsAsync(suitePath, suite, agentName ?? "unknown", [(null, results)], junitPath, prArtifact, baseline, directory).ConfigureAwait(
				false
			) is var emitted && emitted != ExitCode.Ok
		)
			return emitted;
		return results.All(r => r.Pass) ? ExitCode.Ok : ExitCode.Failed;
	}

	/// <summary>
	/// The outputs a CI system reads, written after a run or a regrade: a JUnit file when asked for with <c>--junit</c>, and, when running in
	/// GitHub Actions (detected, never configured), an <c>::error</c> annotation per failed scenario and the report in the job's step summary.
	/// With <paramref name="prArtifact"/> (an artifact name) the report is also published to the pull request; that only ever warns.
	/// </summary>
	private async Task<int> EmitReportsAsync(
		string suitePath,
		Model.Suite suite,
		string agentName,
		IReadOnlyList<(string? Arm, IReadOnlyList<ScenarioResult> Results)> arms,
		string? junitPath,
		string? prArtifact,
		string? baseline,
		string? summaryDirectory
	)
	{
		if (junitPath is not null)
		{
			var target = Path.GetFullPath(junitPath, currentDirectory);
			try
			{
				if (Path.GetDirectoryName(target) is { Length: > 0 } folder)
					Directory.CreateDirectory(folder);
				File.WriteAllText(target, JUnitReport.Render([.. arms.Select(a => new JUnitSuite(suite.Name, agentName, a.Arm, a.Results))]));
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				error.WriteLine($"could not write the JUnit report to {target}: {e.Message}");
				return ExitCode.Io;
			}

			output.WriteLine($"JUnit report: {target}");
		}

		var markdown = new System.Text.StringBuilder();
		if (GitHubActions.IsActive(environment))
		{
			var suiteFile = Path.GetFullPath(suitePath, currentDirectory);
			// A scenario in its own file (a suite folder) is annotated there; anything else points at the suite path.
			string? FileOf(ScenarioResult r) =>
				GitHubActions.RelativeToWorkspace(environment, suite.Scenarios.FirstOrDefault(s => s.Id == r.ScenarioId)?.File ?? suiteFile);

			List<string> annotations = [];
			foreach (var (arm, results) in arms)
			{
				annotations.AddRange(GitHubActions.Annotations(suite.Name, arm, FileOf, results));
				markdown.AppendLine(Report.Render(suite.Name + (arm is null ? "" : $" [{arm}]"), agentName, results, suite.SkillNames));
			}

			GitHubActions.Publish(environment, output, error, annotations, markdown.ToString());
		}

		if (prArtifact is not null)
			await PublishPullRequestArtifactAsync(prArtifact, suite, suitePath, agentName, arms, baseline, summaryDirectory).ConfigureAwait(false);
		return ExitCode.Ok;
	}

	/// <summary>
	/// Publishes what got better to the pull request this job runs for, as a pull request artifact: the axes (see <see cref="AxisReport"/>) on
	/// which this run beats its baseline, and uplift between the suite's first two arms. When nothing did, no artifact is published and the
	/// one an earlier run of this pull request published under the same name is removed. Every refusal and every GitHub error is a warning
	/// (an annotation on GitHub Actions) and the run's exit code stays what the scenarios decided: the report is an extra.
	/// </summary>
	private async Task PublishPullRequestArtifactAsync(
		string name,
		Model.Suite suite,
		string suitePath,
		string agentName,
		IReadOnlyList<(string? Arm, IReadOnlyList<ScenarioResult> Results)> arms,
		string? baseline,
		string? summaryDirectory
	)
	{
		void Warn(string message) =>
			(GitHubActions.IsActive(environment) ? output : error).WriteLine(
				GitHubActions.IsActive(environment) ? GitHubActions.Warning("silk pull request artifact", message) : $"warning: {message}"
			);

		if (!PullRequestArtifact.IsValidName(name))
		{
			Warn(
				$"'{name}' is not a valid artifact name (letters, numbers, spaces, periods, hyphens and underscores, up to 100 characters); nothing was published."
			);
			return;
		}

		IReadOnlyList<TrialPoint>? before = null;
		if (baseline is not null && !TryReadBaseline(baseline, suite, out before))
		{
			Warn($"no pull request artifact was published: the baseline {baseline} could not be read.");
			return;
		}

		var statuses = AxisReport.Evaluate(
			Points(suite, arms[0].Results),
			before,
			arms.Count > 1 ? Points(suite, arms[1].Results) : null,
			arms.Count > 1 ? arms[1].Arm : null,
			arms.Count > 1 ? arms[0].Arm : null
		);
		var changes = statuses.Select(a => a.OnlyMoved()).OfType<AxisStatus>().ToList();
		var failures = Failures(arms);

		// What each axis did goes beside the run, published or not, for the job that comments on the pull request with every suite's.
		string? commit = null;

		void Save(string? published)
		{
			if (summaryDirectory is null)
				return;
			try
			{
				Directory.CreateDirectory(summaryDirectory);
				File.WriteAllText(
					Path.Combine(summaryDirectory, AxisSummary.FileName),
					new AxisSummary(suite.Name, agentName, commit, published, [.. statuses.Select(a => new AxisCell(a.Axis, a.Direction, a.Headline))]).ToJson()
				);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				Warn($"could not write {AxisSummary.FileName}: {e.Message}");
			}
		}

		if (PullRequestArtifact.Resolve(environment, out var reason) is not { } target)
		{
			Warn($"no pull request artifact was published: {reason}.");
			Save(null);
			return;
		}

		commit = target.HeadSha;
		if (environment("GITHUB_TOKEN") is not { Length: > 0 } token)
		{
			Warn("no pull request artifact was published: GITHUB_TOKEN is not set; pass the job's token as env GITHUB_TOKEN, with 'pull-requests: write'.");
			Save(null);
			return;
		}

		using var http = new HttpClient(createPublishHandler?.Invoke() ?? new SocketsHttpHandler { AllowAutoRedirect = false })
		{
			Timeout = TimeSpan.FromSeconds(30)
		};
		if (changes.Count == 0 && failures.Count == 0)
		{
			output.WriteLine(
				"Nothing changed and nothing failed, so no pull request artifact was published." +
					(before is null && arms.Count < 2
						? " With nothing to compare against it never will: pass --baseline <an earlier run folder>, or give the suite two arms."
						: "")
			);
			var removed = await PullRequestArtifact.RetractAsync(http, target, name, token).ConfigureAwait(false);
			if (removed.Message.Length > 0)
			{
				if (removed.Published)
					output.WriteLine(removed.Message);
				else
					Warn(removed.Message);
			}

			Save(null);
			return;
		}

		var server = environment("GITHUB_SERVER_URL") ?? "https://github.com";
		var runUrl = environment("GITHUB_RUN_ID") is { Length: > 0 } run ? $"{server.TrimEnd('/')}/{target.Repository}/actions/runs/{run}" : null;
		Dictionary<string, string> scenarioUrls = [];
		foreach (var scenario in suite.Scenarios)
			if (GitHubActions.RelativeToWorkspace(environment, Path.GetFullPath(scenario.File ?? suitePath, currentDirectory)) is { } relative)
				scenarioUrls[scenario.Id] = $"{server.TrimEnd('/')}/{target.Repository}/blob/{target.HeadSha}/{relative}";
		var html = HtmlReport.Render(suite.Name, agentName, changes, failures, target.HeadSha, runUrl, scenarioUrls);
		var result = await PullRequestArtifact.PublishAsync(http, target, name, html, token).ConfigureAwait(false);
		if (result.Published)
			output.WriteLine(result.Message);
		else
			Warn(result.Message);
		Save(result.Published ? name : null);
	}

	/// <summary>
	/// Puts what each suite of a pull request did on every axis into one comment: reads the <c>axes.json</c> files under
	/// <paramref name="folders"/> and creates or updates silk's comment on the pull request this job runs for. Says nothing and comments
	/// nothing when no suite could read an axis. Like the artifact, it only ever warns.
	/// </summary>
	public async Task<int> PullRequestCommentAsync(IReadOnlyList<string> folders)
	{
		List<AxisSummary> suites = [];
		foreach (var folder in folders)
		{
			var root = Path.GetFullPath(folder, currentDirectory);
			if (!Directory.Exists(root))
			{
				error.WriteLine($"no such folder: {root}");
				return ExitCode.Usage;
			}

			foreach (var file in Directory.EnumerateFiles(root, AxisSummary.FileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
			{
				try
				{
					suites.Add(AxisSummary.FromJson(File.ReadAllText(file)));
				}
				catch (Exception e) when (e is FormatException or IOException)
				{
					error.WriteLine($"{file}: {e.Message}");
					return ExitCode.Io;
				}
			}
		}

		void Warn(string message) =>
			(GitHubActions.IsActive(environment) ? output : error).WriteLine(
				GitHubActions.IsActive(environment) ? GitHubActions.Warning("silk pull request comment", message) : $"warning: {message}"
			);

		if (!PullRequestComment.HasContent(suites))
		{
			output.WriteLine($"No suite read an axis ({suites.Count} summary file(s)), so there is nothing to comment.");
			return ExitCode.Ok;
		}

		if (PullRequestArtifact.Resolve(environment, out var reason) is not { } target)
		{
			Warn($"no comment was made: {reason}.");
			return ExitCode.Ok;
		}

		if (environment("GITHUB_TOKEN") is not { Length: > 0 } token)
		{
			Warn("no comment was made: GITHUB_TOKEN is not set; pass the job's token as env GITHUB_TOKEN, with 'pull-requests: write'.");
			return ExitCode.Ok;
		}

		var server = environment("GITHUB_SERVER_URL") ?? "https://github.com";
		var runUrl = environment("GITHUB_RUN_ID") is { Length: > 0 } run ? $"{server.TrimEnd('/')}/{target.Repository}/actions/runs/{run}" : null;
		using var http = new HttpClient(createPublishHandler?.Invoke() ?? new SocketsHttpHandler { AllowAutoRedirect = false })
		{
			Timeout = TimeSpan.FromSeconds(30)
		};
		var result = await PullRequestComment.UpsertAsync(http, target, PullRequestComment.Render(suites, target, server, runUrl), token).ConfigureAwait(false);
		if (result.Published)
			output.WriteLine(result.Message);
		else
			Warn(result.Message);
		return ExitCode.Ok;
	}

	/// <summary>
	/// The scenarios that failed in any trial, with why: the run's own failure (cut short), or the deterministic checks that did not hold. The
	/// output of an outcome command and the judge's words are left out: the page is public on a public repository.
	/// </summary>
	private static List<FailedScenario> Failures(IReadOnlyList<(string? Arm, IReadOnlyList<ScenarioResult> Results)> arms)
	{
		List<FailedScenario> failures = [];
		foreach (var (arm, results) in arms)
		{
			foreach (var g in results.GroupBy(r => r.ScenarioId, StringComparer.Ordinal))
			{
				var failed = g.Where(r => !r.Pass).OrderBy(r => r.Trial).ToList();
				if (failed.Count == 0)
					continue;
				var first = failed[0];
				var reason = first.Transcript.RunFailed
					? Cut(first.Transcript.FailureReason ?? "the agent run failed")
					: first.StructuralViolations.Count > 0
						? Cut(string.Join("; ", first.StructuralViolations.Distinct(StringComparer.Ordinal)))
						: first.OutcomeViolations is { Count: > 0 } ? "an outcome command did not exit 0" : "a judge criterion was not met";
				failures.Add(new FailedScenario(arm is null ? g.Key : $"{g.Key} [{arm}]", failed.Count, g.Count(), reason));
			}
		}

		return failures;

		static string Cut(string text)
		{
			text = text.ReplaceLineEndings(" ");
			return text.Length > 200 ? text[..200] + "..." : text;
		}
	}

	/// <summary>The trials of one arm reduced to what the axes read.</summary>
	private static List<TrialPoint> Points(Model.Suite suite, IReadOnlyList<ScenarioResult> results)
	{
		var skills = suite.SkillNames;
		return [
			.. results.Select(
				r => new TrialPoint(
					r.ScenarioId,
					r.Trial,
					r.Pass,
					r.Transcript.Usage,
					suite.Scenarios.FirstOrDefault(s => s.Id == r.ScenarioId)?.Triggers,
					ActivatedIn(r.Transcript, skills)
				)
			)
		];
	}

	/// <summary>The skills of the suite the agent loaded, as <c>silk triggers</c> counts them.</summary>
	private static List<string> ActivatedIn(Transcript transcript, IReadOnlyCollection<string> skills) =>
		[.. Checking.SkillActivation.Detect(transcript, skills).Where(a => skills.Count == 0 || skills.Contains(a))];

	/// <summary><c>--baseline</c> only has a meaning with <c>--pr-artifact</c>, and must be readable: said before anything is spent.</summary>
	private bool TryCheckBaseline(Model.Suite suite, string? prArtifact, string? baseline)
	{
		if (baseline is null)
			return true;
		if (prArtifact is null)
		{
			error.WriteLine("--baseline is what --pr-artifact compares the run with; pass both, or neither.");
			return false;
		}

		return TryReadBaseline(baseline, suite, out _);
	}

	/// <summary>
	/// A saved run folder as trial points: each scenario's outcomes from <c>results.json</c>, and the usage and skill activation from the
	/// trial files beside it. Activation is read against the suite as it is now, as <c>silk triggers</c> reads a saved run. A trial whose
	/// file is missing keeps its outcome and says nothing about cost or activation.
	/// </summary>
	private bool TryReadBaseline(string path, Model.Suite suite, out IReadOnlyList<TrialPoint> points)
	{
		points = [];
		var directory = Path.GetFullPath(path, currentDirectory);
		if (File.Exists(directory) && Path.GetFileName(directory) == RunSummary.FileName)
			directory = Path.GetDirectoryName(directory);
		if (!Directory.Exists(directory))
		{
			error.WriteLine($"no such baseline run folder: {directory}");
			return false;
		}

		// An accepted baseline (silk accept) rather than a run folder: its scenarios, with the skills they expect read from the suite as it is now.
		if (BaselineStore.IsBaseline(directory))
		{
			try
			{
				points =
				[
					.. BaselineStore
						.Read(directory, id => suite.Scenarios.FirstOrDefault(sc => sc.Id == id)?.Triggers)
						.Where(kv => kv.Key.Arm is null)
						.SelectMany(kv => kv.Value)
				];
				return true;
			}
			catch (Exception e) when (e is FormatException or IOException)
			{
				error.WriteLine(e.Message);
				return false;
			}
		}

		if (!TryReadSummary(directory, out var summary))
			return false;
		List<TrialPoint> list = [];
		foreach (var score in summary.Scenarios)
		{
			var files = TrialFiles(directory, score.Id).ToDictionary(f => f.Trial, f => f.File);
			var triggers = suite.Scenarios.FirstOrDefault(s => s.Id == score.Id)?.Triggers;
			for (var i = 0; i < score.Outcomes.Count; i++)
			{
				Usage? usage = null;
				IReadOnlyList<string>? activated = null;
				if (files.TryGetValue(i + 1, out var file))
				{
					try
					{
						var transcript = TranscriptJson.FromJson((JsonNode.Parse(File.ReadAllText(file)) as JsonObject)?["transcript"]);
						usage = transcript.Usage;
						activated = ActivatedIn(transcript, suite.SkillNames);
					}
					catch (Exception e) when (e is FormatException or IOException or System.Text.Json.JsonException)
					{
						error.WriteLine($"{file}: {e.Message}");
						return false;
					}
				}

				list.Add(new TrialPoint(score.Id, i + 1, score.Outcomes[i], usage, triggers, activated));
			}
		}

		points = list;
		return true;
	}

	/// <summary>
	/// Reports, from a saved run, whether each scenario that states <c>triggers:</c> activated the skill it should (or, for
	/// <c>none</c>, activated no skill), with the trigger rate and the false-trigger rate. Runs no agent.
	/// </summary>
	public int Triggers(string suitePath, string runDirectory, string? split = null)
	{
		if (!TryLoad(suitePath, out var suite, out var suiteDirectory))
			return ExitCode.Usage;
		if (!TryReadSplits(split, out var splits))
			return ExitCode.Usage;
		suite = suite with { Scenarios = [.. suite.Scenarios.Where(s => SplitRuns(s, splits))] };
		var directory = Path.GetFullPath(runDirectory, currentDirectory);
		if (!Directory.Exists(directory))
		{
			error.WriteLine($"no such run folder: {directory}");
			return ExitCode.Usage;
		}

		// A run of a suite with arms has a folder per arm; each is a bundle to report, and together they are a sweep.
		var armRuns = (suite.Arms ?? new Dictionary<string, ArmSpec>()).Where(a => Directory.Exists(Path.Combine(directory, a.Key))).ToList();
		if (armRuns.Count == 0)
		{
			var single = ReadTriggers(suite, directory, suite.SkillNames);
			return single is null ? ExitCode.Io : TriggerExit(single);
		}

		List<(string Arm, IReadOnlyList<string> Skills, TriggerRun Run)> runs = [];
		foreach (var (arm, armSpec) in armRuns)
		{
			var armSkills = armSpec.Skills;
			var names = armSkills.Select(Suite.SkillName).Distinct(StringComparer.Ordinal).ToList();
			output.WriteLine($"##### {arm} ({names.Count} skill{(names.Count == 1 ? "" : "s")}) #####");
			var run = ReadTriggers(suite, Path.Combine(directory, arm), names);
			if (run is null)
				return ExitCode.Io;
			runs.Add((arm, armSkills, run));
			output.WriteLine();
		}

		output.WriteLine("by bundle:");
		output.WriteLine($"  {"arm",-14}{"skills",-8}{"trigger rate",-18}{"false-trigger rate",-21}descriptions");
		foreach (var (arm, armSkills, run) in runs)
		{
			var tokens = SkillFootprint.EstimateTokens(armSkills.Select(k => Path.GetFullPath(k, suiteDirectory)));
			output.WriteLine(
				$"  {arm,-14}{armSkills.Count,-8}{Rate(run.Stats.TriggerRate, run.Stats.Triggered, run.Stats.ExpectedTrials),-18}{Rate(run.Stats.FalseTriggerRate, run.Stats.FalseTriggers, run.Stats.QuietTrials),-21}about {tokens} tokens"
			);
		}

		output.WriteLine("(descriptions: an estimate from each skill's name and description at four characters a token, not a measurement of any agent)");
		return runs.Select(r => TriggerExit(r.Run)).DefaultIfEmpty(ExitCode.Usage).Max();
	}

	private sealed record TriggerRun(TriggerStats Stats);

	private static int TriggerExit(TriggerRun run) =>
		run.Stats.ExpectedTrials + run.Stats.QuietTrials == 0
			? ExitCode.Usage
			: run.Stats.Triggered == run.Stats.ExpectedTrials && run.Stats.FalseTriggers == 0 ? ExitCode.Ok : ExitCode.Failed;

	private static string Rate(double? rate, int count, int of) => rate is { } r ? $"{r:0%} ({count}/{of})" : "n/a";

	/// <summary>Prints each saved trial of a run folder against what it should have triggered, then the rates. Null on an unreadable file.</summary>
	private TriggerRun? ReadTriggers(Suite suite, string directory, IReadOnlyList<string> skills)
	{
		int expected = 0, triggered = 0, quiet = 0, falseTriggers = 0;
		var takers = new TriggerTakers(skills);
		foreach (var scenario in suite.Scenarios.Where(s => s.Triggers is not null))
		{
			var files = TrialFiles(directory, scenario.Id);
			if (files.Count == 0)
			{
				output.WriteLine($"{scenario.Id,-40}no saved trials");
				continue;
			}

			foreach (var (trial, file) in files)
			{
				Transcript transcript;
				try
				{
					transcript = TranscriptJson.FromJson((JsonNode.Parse(File.ReadAllText(file)) as JsonObject)?["transcript"]);
				}
				catch (Exception e) when (e is FormatException or IOException or System.Text.Json.JsonException)
				{
					error.WriteLine($"{file}: {e.Message}");
					return null;
				}

				var activated = Checking.SkillActivation.Detect(transcript, skills);
				var none = string.Equals(scenario.Triggers, "none", StringComparison.OrdinalIgnoreCase);
				takers.Add(scenario.Triggers!, [.. activated.Where(a => skills.Contains(a))]);
				bool ok;
				if (none)
				{
					var unwanted = activated.Where(a => skills.Count == 0 || skills.Contains(a)).ToList();
					quiet++;
					ok = unwanted.Count == 0;
					if (!ok)
						falseTriggers++;
				}
				else
				{
					expected++;
					ok = activated.Contains(scenario.Triggers);
					if (ok)
						triggered++;
				}

				output.WriteLine(
					$"{scenario.Id + (files.Count > 1 ? $" t{trial}" : ""),-40}{(ok ? "ok  " : "MISS")} expected {scenario.Triggers}; activated {(activated.Count == 0 ? "(none)" : string.Join(", ", activated))}"
				);
			}
		}

		var stats = new TriggerStats(expected, triggered, quiet, falseTriggers);
		if (takers.HasSeveralSkills)
		{
			output.WriteLine();
			output.WriteLine("who took each prompt:");
			foreach (var line in takers.Lines())
				output.WriteLine($"  {line}");
		}

		output.WriteLine();
		output.WriteLine(
			$"trigger rate:       {(stats.TriggerRate is { } t ? $"{t:0%} ({triggered}/{expected})" : "n/a (no scenario should trigger a skill)")}"
		);
		output.WriteLine(
			$"false-trigger rate: {(stats.FalseTriggerRate is { } f ? $"{f:0%} ({falseTriggers}/{quiet})" : "n/a (no scenario has triggers: none)")}"
		);
		return new TriggerRun(stats);
	}

	/// <summary>
	/// Writes a suite from a skill's <c>evals/evals.json</c> (agentskills.io format): every eval becomes a scenario run with and
	/// without the skill. Refuses to overwrite a file that is there.
	/// </summary>
	public int ImportEvals(string skillDirectory, string? outputPath)
	{
		var skill = Path.GetFullPath(skillDirectory, currentDirectory);
		var evalsFile = Path.Combine(skill, "evals", "evals.json");
		if (!File.Exists(evalsFile))
		{
			error.WriteLine($"no evals/evals.json in {skill}.");
			return ExitCode.Usage;
		}

		var target = Path.GetFullPath(
			outputPath ?? Path.Combine(skill, "evals", Path.GetFileName(skill.TrimEnd(Path.DirectorySeparatorChar)) + ".silk.yaml"),
			currentDirectory
		);
		if (File.Exists(target))
		{
			error.WriteLine($"{target} exists; not overwriting it.");
			return ExitCode.Usage;
		}

		string yaml;
		try
		{
			var relative = Path.GetRelativePath(Path.GetDirectoryName(target) ?? currentDirectory, skill);
			yaml = Importing.AgentSkillsEvals.ToSuiteYaml(File.ReadAllText(evalsFile), relative);
			Model.SuiteLoader.Parse(yaml); // what is written must load
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.WriteAllText(target, yaml);
		}
		catch (Exception e) when (e is FormatException or IOException)
		{
			error.WriteLine($"{evalsFile}: {e.Message}");
			return e is IOException ? ExitCode.Io : ExitCode.Usage;
		}

		output.WriteLine($"wrote {target}: run it with 'silk run {target}'; the with-skill and without-skill arms are compared.");
		return ExitCode.Ok;
	}

	/// <summary>
	/// Writes a draft suite for a skill: a model reads SKILL.md and proposes task and negative scenarios, silk writes the file and
	/// checks that it loads. Refuses to overwrite a file that is there.
	/// </summary>
	public async Task<int> DraftAsync(
		string skillDirectory,
		string? outputPath,
		int tasks,
		int negatives,
		JudgeChoice choice,
		CancellationToken cancellationToken
	)
	{
		var skill = Path.GetFullPath(skillDirectory, currentDirectory);
		var skillFile = Path.Combine(skill, "SKILL.md");
		if (!File.Exists(skillFile))
		{
			error.WriteLine($"no SKILL.md in {skill}.");
			return ExitCode.Usage;
		}

		if (tasks < 1 || negatives < 0)
		{
			error.WriteLine("--tasks must be at least 1 and --negatives at least 0.");
			return ExitCode.Usage;
		}

		var name = Suite.SkillName(skill);
		var target = Path.GetFullPath(outputPath ?? Path.Combine(skill, "tests", "silk", name + ".silk.yaml"), currentDirectory);
		if (File.Exists(target))
		{
			error.WriteLine($"{target} exists; not overwriting it.");
			return ExitCode.Usage;
		}

		IChatClient chat;
		try
		{
			chat = (createChat ?? throw new InvalidOperationException("this build has no chat model.")).Invoke(choice, 8000);
		}
		catch (InvalidOperationException e)
		{
			error.WriteLine(e.Message);
			return ExitCode.Usage;
		}

		var files = Directory
			.EnumerateFiles(skill, "*", SearchOption.AllDirectories)
			.Select(f => Path.GetRelativePath(skill, f).Replace('\\', '/'))
			.Where(f => f != "SKILL.md" && !f.StartsWith("tests/", StringComparison.Ordinal))
			.Order(StringComparer.Ordinal)
			.ToList();
		string yaml;
		try
		{
			var reply = await chat.CompleteAsync(
				Drafting.SkillDraft.System,
				Drafting.SkillDraft.BuildPrompt(name, File.ReadAllText(skillFile), files, tasks, negatives),
				cancellationToken
			).ConfigureAwait(false);
			// Always through the skill's parent: a path that ends in ".." (the skill is an ancestor of the file) would name the skill "..".
			var relative = Path.GetRelativePath(
				Path.GetDirectoryName(target) ?? currentDirectory,
				Path.GetDirectoryName(skill.TrimEnd(Path.DirectorySeparatorChar)) ?? skill
			) + "/" + name;
			yaml = Drafting.SkillDraft.ToSuiteYaml(name, relative, Drafting.SkillDraft.Parse(reply));
			Model.SuiteLoader.Parse(yaml); // what is written must load
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.WriteAllText(target, yaml);
		}
		catch (Exception e) when (e is FormatException or HttpRequestException or JudgeFormatException or JudgeRefusalException or JudgeTruncatedException or IOException)
		{
			error.WriteLine($"could not draft a suite for {name}: {e.Message}");
			return e is FormatException ? ExitCode.Failed : ExitCode.Io;
		}

		output.WriteLine($"wrote {target}: a DRAFT, review it, then run it with 'silk run {target}'.");
		return ExitCode.Ok;
	}

	/// <summary>The name the documentation server is given to the agent, which the evidence check keys on.</summary>
	public const string DocsServerName = "elastic-docs";

	/// <summary>Serves a documentation source as an MCP server on the given streams; see <see cref="DocsMcpServer"/>.</summary>
	/// <param name="sourceFile">The source file.</param>
	/// <param name="input">The requests.</param>
	/// <param name="responses">The responses.</param>
	/// <param name="cancellationToken">Stops serving.</param>
	public async Task<int> DocsMcpAsync(string sourceFile, TextReader input, TextWriter responses, CancellationToken cancellationToken)
	{
		Freshness.DocsSource source;
		try
		{
			source = Freshness.DocsSource.Parse(File.ReadAllText(Path.GetFullPath(sourceFile, currentDirectory)));
		}
		catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
		{
			error.WriteLine($"{sourceFile}: {e.Message}");
			return ExitCode.Usage;
		}

		using var http = new HttpClient(createLinkHandler?.Invoke() ?? new SocketsHttpHandler { AllowAutoRedirect = true })
		{
			Timeout = TimeSpan.FromSeconds(30)
		};
		http.DefaultRequestHeaders.UserAgent.ParseAdd("silk-docs-source");
		await DocsMcpServer.RunAsync(input, responses, source, http, environment, cancellationToken).ConfigureAwait(false);
		return ExitCode.Ok;
	}

	/// <summary>
	/// Checks skills' claims against the current documentation: for each skill an agent with the docs MCP server reads a copy of it and
	/// reports findings, and silk verifies every quote against what the docs tools returned. Exit 1 when a claim is stale and not
	/// accepted, 3 when a skill's run failed.
	/// </summary>
	public async Task<int> FreshnessAsync(
		IReadOnlyList<string> skillDirectories,
		string agentName,
		string docsUrl,
		string? outputDirectory,
		int maxTurns,
		int timeoutSeconds,
		string? agentModel,
		CancellationToken cancellationToken,
		string? contextFile = null,
		string? acceptedFile = null,
		int parallel = 1,
		string? sarifFile = null,
		bool sarifUnverifiable = false,
		string checkLinks = "elastic",
		string? patchFile = null,
		string? docsSourceFile = null
	)
	{
		Freshness.DocsSource? docsSource = null;
		if (docsSourceFile is not null)
		{
			var sourcePath = Path.GetFullPath(docsSourceFile, currentDirectory);
			try
			{
				docsSource = Freshness.DocsSource.Parse(File.ReadAllText(sourcePath));
			}
			catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
			{
				error.WriteLine($"--docs-source {docsSourceFile}: {e.Message}");
				return ExitCode.Usage;
			}

			docsSourceFile = sourcePath;
		}

		if (checkLinks is not ("elastic" or "all" or "none"))
		{
			error.WriteLine($"--check-links '{checkLinks}' is not elastic, all or none.");
			return ExitCode.Usage;
		}

		string? context = null;
		if (contextFile is not null)
		{
			var contextPath = Path.GetFullPath(contextFile, currentDirectory);
			if (!File.Exists(contextPath))
			{
				error.WriteLine($"--context file not found: {contextPath}");
				return ExitCode.Usage;
			}

			context = File.ReadAllText(contextPath);
		}

		IReadOnlyList<Freshness.AcceptedFinding> accepted = [];
		if (acceptedFile is not null)
		{
			var acceptedPath = Path.GetFullPath(acceptedFile, currentDirectory);
			if (!File.Exists(acceptedPath))
			{
				error.WriteLine($"--accepted file not found: {acceptedPath}");
				return ExitCode.Usage;
			}

			try
			{
				accepted = Freshness.FreshnessCheck.LoadAccepted(File.ReadAllText(acceptedPath));
			}
			catch (FormatException e)
			{
				error.WriteLine($"--accepted {acceptedPath}: {e.Message}");
				return ExitCode.Usage;
			}
		}

		if (skillDirectories.Count == 0)
		{
			error.WriteLine("name at least one skill folder.");
			return ExitCode.Usage;
		}

		if (parallel < 1)
		{
			error.WriteLine("--parallel must be at least 1.");
			return ExitCode.Usage;
		}

		if (!Uri.TryCreate(docsUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
		{
			error.WriteLine($"--docs-url '{docsUrl}' is not an http or https URL.");
			return ExitCode.Usage;
		}

		var agent = createAgent(agentName);
		if (agent is null)
		{
			error.WriteLine($"unknown agent '{agentName}'.");
			return ExitCode.Usage;
		}

		var skills = skillDirectories.Select(d => Path.GetFullPath(d, currentDirectory).TrimEnd(Path.DirectorySeparatorChar)).ToList();
		foreach (var skill in skills)
			if (!File.Exists(Path.Combine(skill, "SKILL.md")))
			{
				error.WriteLine($"no SKILL.md in {skill}.");
				return ExitCode.Usage;
			}

		var names = FreshnessNames(skills);
		var many = skills.Count > 1;
		var root = Path.GetFullPath(
			outputDirectory ?? (many ? Path.Combine(".silk", "freshness") : Path.Combine(".silk", "freshness", names[0])),
			currentDirectory
		);
		var results = new Freshness.SkillFreshness?[skills.Count];
		var gate = new SemaphoreSlim(parallel);
		var write = new object();
		using var http = checkLinks == "none"
			? null
			: new HttpClient(createLinkHandler?.Invoke() ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
		http?.DefaultRequestHeaders.UserAgent.ParseAdd("silk-freshness");
		Func<Uri, bool> includeLink = checkLinks == "all" ? u => u.Scheme is "http" or "https" : Freshness.SourceLinks.IsElastic;
		await Task.WhenAll(skills.Select((skill, index) => Task.Run(async () =>
		{
			await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				var o = new StringWriter();
				var e = new StringWriter();
				var target = many ? Path.Combine(root, names[index]) : root;
				var (code, findings) = await FreshnessOneAsync(
					skill,
					names[index],
					target,
					agent,
					docsUrl,
					maxTurns,
					timeoutSeconds,
					agentModel,
					context,
					accepted,
					http,
					includeLink,
					o,
					e,
					cancellationToken,
					docsSource is null ? null : (docsSource, docsSourceFile!)
				).ConfigureAwait(false);
				results[index] = new Freshness.SkillFreshness(names[index], code, findings, skill);
				lock (write)
				{
					output.Write(o.ToString());
					error.Write(e.ToString());
				}
			}
			finally
			{
				gate.Release();
			}
		}))).ConfigureAwait(false);

		var all = results.Select(r => r!).ToList();
		var report = many
			? Freshness.FreshnessCheck.RenderSummary(all)
			: all[0].Findings is null
				? $"# Freshness: {all[0].Name}\n\nThe check could not run.\n"
				: Freshness.FreshnessCheck.Render(all[0].Name, all[0].Findings!);
		if (sarifFile is not null)
		{
			try
			{
				var sarifPath = Path.GetFullPath(sarifFile, currentDirectory);
				Directory.CreateDirectory(Path.GetDirectoryName(sarifPath)!);
				var version = typeof(SilkCli)
					.Assembly
					.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
					.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
					.FirstOrDefault()?.InformationalVersion ?? "unknown";
				File.WriteAllText(
					sarifPath,
					Freshness
						.FreshnessReports
						.Sarif(all, RepoPath, sarifUnverifiable, version)
						.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
				);
				output.WriteLine($"wrote {sarifPath}");
			}
			catch (IOException e)
			{
				error.WriteLine(e.Message);
				return ExitCode.Io;
			}
		}

		if (patchFile is not null)
		{
			try
			{
				var patchPath = Path.GetFullPath(patchFile, currentDirectory);
				Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
				var (patch, edits, files) = Freshness.FreshnessPatch.Build(all, RepoPath);
				File.WriteAllText(patchPath, patch);
				output.WriteLine(
					edits == 0
						? $"wrote {patchPath}: no edits suggested."
						: $"wrote {patchPath}: {edits} suggested edit(s) in {files} file(s); review it, then apply it with 'git apply {patchFile}'."
				);
			}
			catch (IOException e)
			{
				error.WriteLine(e.Message);
				return ExitCode.Io;
			}
		}

		GitHubActions.Publish(
			environment,
			output,
			error,
			Freshness.FreshnessReports.Annotations(all, path => GitHubActions.RelativeToWorkspace(environment, path)),
			report
		);
		if (many)
		{
			try
			{
				Directory.CreateDirectory(root);
				File.WriteAllText(
					Path.Combine(root, "summary.json"),
					Freshness.FreshnessCheck.SummaryJson(all).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
				);
				var summary = Freshness.FreshnessCheck.RenderSummary(all);
				File.WriteAllText(Path.Combine(root, "summary.md"), summary);
				output.WriteLine(summary);
			}
			catch (IOException e)
			{
				error.WriteLine(e.Message);
				return ExitCode.Io;
			}
		}

		return all.Max(r => r.ExitCode);
	}

	/// <summary>A file's path for a report: relative to the repository (<c>GITHUB_WORKSPACE</c>) when it is inside it, else to the working directory.</summary>
	private string RepoPath(string fullPath) =>
		GitHubActions.RelativeToWorkspace(environment, fullPath) ?? Path.GetRelativePath(currentDirectory, fullPath).Replace('\\', '/');

	/// <summary>The name each skill is reported under: its folder name, or parent-folder-name when two share one.</summary>
	private static List<string> FreshnessNames(List<string> skills)
	{
		var names = skills.Select(Suite.SkillName).ToList();
		return [.. names.Select((n, i) => names.Count(x => x == n) > 1 ? Suite.SkillName(Path.GetDirectoryName(skills[i])!) + "-" + n : n)];
	}

	private static async Task<(int ExitCode, IReadOnlyList<Freshness.FreshnessFinding>? Findings)> FreshnessOneAsync(
		string skill,
		string name,
		string target,
		IAgentRunner agent,
		string docsUrl,
		int maxTurns,
		int timeoutSeconds,
		string? agentModel,
		string? context,
		IReadOnlyList<Freshness.AcceptedFinding> accepted,
		HttpClient? http,
		Func<Uri, bool> includeLink,
		TextWriter o,
		TextWriter e,
		CancellationToken cancellationToken,
		(Freshness.DocsSource Source, string File)? custom = null
	)
	{
		var workspace = Path.Combine(Path.GetTempPath(), "silk-fresh-" + Guid.NewGuid().ToString("N")[..8]);
		var copy = Path.Combine(workspace, "skill", name);
		try
		{
			CopySkill(skill, copy);
			var links = Freshness.SourceLinks.Extract(skill, includeLink);
			var cited = custom is null ? Freshness.SourceLinks.Extract(skill, Freshness.SourceLinks.IsElastic).Select(l => l.Url).ToList() : [];
			IReadOnlyList<Freshness.FreshnessFinding> linkFindings = [];
			if (http is not null && links.Count > 0)
			{
				o.WriteLine($"checking {links.Count} cited page(s) of {name}...");
				linkFindings = Freshness.SourceLinks.ToFindings(
					await Freshness.SourceLinks.CheckAsync(links, http, 8, cancellationToken).ConfigureAwait(false)
				);
			}

			// a source that is not an MCP server is served by silk itself, started as a stdio server, so its answers are tool results like any other
			var serverName = custom is null ? DocsServerName : DocsMcpServer.ServerName;
			var server = custom is null
				? new ResolvedMcpServer(DocsServerName, "http", docsUrl, null, [], new Dictionary<string, string>(), new Dictionary<string, string>())
				: new ResolvedMcpServer(
					serverName,
					"stdio",
					null,
					Environment.ProcessPath ?? "silk",
					["docs-mcp", custom.Value.File],
					new Dictionary<string, string>(),
					new Dictionary<string, string>()
				);
			var prompt = custom is { } c
				? new Freshness.DocsPrompt(
					serverName,
					$"the documentation source '{c.Source.Name}'",
					c.Source is Freshness.OpenApiSource ? "search the operations of its API and read one" : "search it",
					$"{c.Source.Name}"
				)
				: null;
			o.WriteLine($"checking {name} against {(custom is null ? docsUrl : custom.Value.File)} with {agent.Name}...");
			var transcript = await agent.RunAsync(
				new TrialSpec(
					Freshness.FreshnessCheck.BuildPrompt(name, "skill/" + name, context, cited, prompt),
					workspace,
					[server],
					maxTurns,
					TimeSpan.FromSeconds(timeoutSeconds),
					new Dictionary<string, string>(),
					Model: agentModel
				),
				cancellationToken
			).ConfigureAwait(false);

			Directory.CreateDirectory(target);
			File.WriteAllText(Path.Combine(target, "transcript.json"), TranscriptJson.ToJson(transcript).ToJsonString());
			if (transcript.RunFailed || transcript.FinalAnswer is null)
			{
				e.WriteLine($"{name}: the agent run failed: {transcript.FailureReason ?? "no final answer"}");
				return (ExitCode.Io, null);
			}

			if (transcript.McpErrors is { Count: > 0 } broken)
			{
				e.WriteLine($"{name}: the documentation server could not be used ({string.Join(", ", broken)}): nothing can be verified.");
				return (ExitCode.Io, null);
			}

			var findings = Freshness.FreshnessPatch.VerifyEdits(
				skill,
				Freshness.FreshnessCheck.ApplyAccepted(
					name,
					[.. Freshness.FreshnessCheck.Evaluate(transcript.FinalAnswer, transcript.ToolCalls, serverName), .. linkFindings],
					accepted
				)
			);
			File.WriteAllText(
				Path.Combine(target, "freshness.json"),
				Freshness.FreshnessCheck.ToJson(name, findings).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
			);
			var report = Freshness.FreshnessCheck.Render(name, findings);
			File.WriteAllText(Path.Combine(target, "freshness.md"), report);
			o.WriteLine(report);
			o.WriteLine($"wrote {target}");
			return (findings.Any(f => f.Verdict == Freshness.FreshnessVerdict.Stale && f.Accepted is null) ? ExitCode.Failed : ExitCode.Ok, findings);
		}
		catch (FormatException ex)
		{
			e.WriteLine($"{name}: could not read the agent's findings: {ex.Message}");
			return (ExitCode.Failed, null);
		}
		catch (IOException ex)
		{
			e.WriteLine($"{name}: {ex.Message}");
			return (ExitCode.Io, null);
		}
		finally
		{
			if (Directory.Exists(workspace))
				Directory.Delete(workspace, true);
		}
	}

	private static void CopySkill(string source, string destination)
	{
		Directory.CreateDirectory(destination);
		foreach (var file in Directory.GetFiles(source))
			File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
		foreach (var directory in Directory.GetDirectories(source))
			if (Path.GetFileName(directory) != "tests") // a skill's own evals are not content an agent is given
				CopySkill(directory, Path.Combine(destination, Path.GetFileName(directory)));
	}

	/// <summary>Lists the agents silk can drive: whether each is installed, its version, its transport and its skills directory.</summary>
	public async Task<int> AgentsAsync(
		IReadOnlyList<Agents.AgentInfo> catalog,
		Func<string, CancellationToken, Task<string?>> probe,
		CancellationToken cancellationToken
	)
	{
		foreach (var info in catalog)
		{
			var version = await probe(info.Executable, cancellationToken).ConfigureAwait(false);
			output.WriteLine(
				$"{info.Name,-10}{(version is null ? "not found" : version),-40}{info.Transport,-8}skills: {info.SkillsDirectory ?? "unsupported"}"
			);
		}

		return ExitCode.Ok;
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

	/// <summary>Whether <paramref name="argument"/> names a suite (a folder, or a <c>*.silk.yaml</c> file) rather than a scenario pattern.</summary>
	private bool IsSuite(string argument)
	{
		var full = Path.GetFullPath(argument, currentDirectory);
		return Directory.Exists(full) ||
			(File.Exists(full) &&
				(full.EndsWith(".silk.yaml", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".silk.yml", StringComparison.OrdinalIgnoreCase)));
	}

	/// <summary>
	/// One suite's run, as trials by arm and scenario: the folder <paramref name="run"/> names (or its sub-folder for this suite), or the
	/// newest run under <c>.silk/runs</c>. A suite with arms has a folder per arm in the run.
	/// </summary>
	private bool TryReadRun(Model.Suite suite, string? run, out Dictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> points, out string folder)
	{
		points = [];
		folder = "";
		string? chosen = null;
		if (run is not null)
		{
			var given = Path.GetFullPath(run, currentDirectory);
			chosen = Directory.Exists(Path.Combine(given, suite.Name)) ? Path.Combine(given, suite.Name) : given;
		}
		else if (Directory.Exists(Path.Combine(currentDirectory, ".silk", "runs")))
		{
			chosen = Directory.EnumerateDirectories(Path.Combine(currentDirectory, ".silk", "runs")).Order(StringComparer.Ordinal).LastOrDefault();
		}

		if (chosen is null || !Directory.Exists(chosen))
		{
			error.WriteLine($"no run to compare: pass --run <run folder> (silk run leaves one under .silk/runs).");
			return false;
		}

		folder = chosen;
		var arms = (suite.Arms ?? new Dictionary<string, ArmSpec>()).Keys.Where(a => Directory.Exists(Path.Combine(chosen, a))).ToList();
		foreach (var arm in arms.Count == 0 ? [null] : arms.Select(a => (string?)a).ToList())
		{
			if (!TryReadBaseline(arm is null ? chosen : Path.Combine(chosen, arm), suite, out var list))
				return false;
			foreach (var g in list.GroupBy(p => p.ScenarioId, StringComparer.Ordinal))
				points[(arm, g.Key)] = [.. g.OrderBy(p => p.Trial)];
		}

		return true;
	}

	private sealed record Loaded(
		string Path,
		Model.Suite Suite,
		string Baseline,
		Dictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> Run,
		IReadOnlyList<BaselineStore.Standing> Standing,
		FactsState? Facts = null
	);

	/// <summary>Whether there is a run to compare: one named, or any under <c>.silk/runs</c>.</summary>
	private bool RunAvailable(string? run) =>
		run is not null ||
			(Directory.Exists(Path.Combine(currentDirectory, ".silk", "runs")) && Directory.EnumerateDirectories(
				Path.Combine(currentDirectory, ".silk", "runs")
			).Any());

	private bool TryStand(IReadOnlyList<string> suites, string? run, FactOptions? facts, CancellationToken cancellationToken, out List<Loaded> loaded)
	{
		loaded = [];
		var paths = suites.Where(IsSuite).ToList();
		if (paths.Count == 0)
		{
			error.WriteLine("name at least one suite (a suite folder or a *.silk.yaml file).");
			return false;
		}

		foreach (var path in paths)
		{
			if (!TryLoad(path, out var suite, out var suiteDirectory))
				return false;
			var baseline = BaselineStore.FolderFor(Path.GetFullPath(path, currentDirectory));
			var withFacts = facts is not null && (facts.Enabled || FactStore.Exists(baseline) || facts.Freshness.Count > 0);
			Dictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> points = [];
			// with facts, a run is optional: a changed tool description is caught with no agent run at all
			if ((!withFacts || RunAvailable(run)) && !TryReadRun(suite, run, out points, out _))
				return false;
			IReadOnlyDictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> accepted = new Dictionary<(string?, string), IReadOnlyList<TrialPoint>>();
			if (Directory.Exists(baseline))
			{
				try
				{
					accepted = BaselineStore.Read(baseline, id => suite.Scenarios.FirstOrDefault(sc => sc.Id == id)?.Triggers);
				}
				catch (Exception e) when (e is FormatException or IOException)
				{
					error.WriteLine(e.Message);
					return false;
				}
			}

			FactsState? state = null;
			if (withFacts)
			{
				state = StandFactsAsync(suite, suiteDirectory, baseline, facts!, cancellationToken).GetAwaiter().GetResult();
				if (state is null)
					return false;
			}

			loaded.Add(
				new Loaded(
					path,
					suite,
					baseline,
					points,
					BaselineStore.Compare(points, accepted, suite.Scenarios.Select(sc => sc.Id).ToHashSet(StringComparer.Ordinal)),
					state
				)
			);
		}

		return true;
	}

	private static string Describe(BaselineStore.Standing st) => st.State switch
	{
		BaselineStore.State.New => "new",
		BaselineStore.State.Orphan => "orphan",
		BaselineStore.State.Changed => "changed",
		_ => "ok",
	};

	/// <summary>
	/// Says which scenarios of each suite differ from the accepted baseline kept beside the suite: <c>changed</c> (an axis moved, with the
	/// rows), <c>new</c> (no baseline yet) and <c>orphan</c> (a baseline for a scenario the suite no longer has). Exits 1 while any is left,
	/// so a pull request that moves the numbers without accepting them fails; <c>silk accept</c> records them. Runs no agent.
	/// </summary>
	public int Status(IReadOnlyList<string> suites, string? run, FactOptions? facts = null, CancellationToken cancellationToken = default)
	{
		if (!TryStand(suites, run, facts, cancellationToken, out var loaded))
			return ExitCode.Usage;
		var pending = 0;
		var problems = 0;
		foreach (var l in loaded)
		{
			var open = l.Standing.Where(st => st.Pending).ToList();
			var openFacts = l.Facts?.Standing.Where(st => st.Pending).ToList() ?? [];
			pending += open.Count + openFacts.Count;
			output.WriteLine(
				$"{l.Suite.Name}: {l.Standing.Count} scenario(s){(l.Facts is null ? "" : $", {l.Facts.Standing.Count} set(s) of facts")}, {open.Count + openFacts.Count} pending, accepted baseline {(Directory.Exists(l.Baseline) ? Path.GetRelativePath(currentDirectory, l.Baseline) : "none yet")}"
			);
			foreach (var st in open)
			{
				output.WriteLine($"  {Describe(st),-8}{BaselineStore.Key(l.Suite.Name, st.Arm, st.Scenario)}");
				foreach (var (axis, row) in st.Axes.SelectMany(a => a.Rows.Where(r => r.Direction != Direction.Same).Select(r => (a.Axis, Row: r))))
					output.WriteLine(
						$"            {axis}: {row.Name}  {row.Before} → {row.After}{(row.Change.Length > 0 ? $" ({row.Change})" : "")}  {(row.Direction == Direction.Better ? "better" : "worse")}"
					);
			}

			if (l.Facts is null)
				continue;
			foreach (var problem in l.Facts.Problems)
			{
				problems++;
				output.WriteLine($"  problem  {problem}");
			}

			foreach (var st in l.Facts.Standing)
			{
				// what changed is written beside the accepted file for review; a set that holds has nothing waiting
				try
				{
					FactStore.SetReceived(l.Baseline, st.Kind, st.Subject, st.State == FactState.Changed ? st.Diff!.Normalized : null);
				}
				catch (Exception e) when (e is IOException or UnauthorizedAccessException)
				{
					error.WriteLine($"could not write the facts for review: {e.Message}");
					return ExitCode.Io;
				}

				if (!st.Pending)
					continue;
				output.WriteLine($"  {Describe(st.State),-8}{BaselineStore.Key(l.Suite.Name, null, $"facts/{st.Kind}/{st.Subject}")}");
				foreach (var c in st.Diff?.Changes ?? [])
				{
					output.WriteLine($"            {c.Key}  [{c.Rule}]");
					output.WriteLine($"              {Shorten(c.Before)}  →  {Shorten(c.After)}");
					if (c.Reason is { Length: > 0 })
						output.WriteLine($"              judge: {c.Reason}");
				}
			}
		}

		if (pending == 0 && problems == 0)
		{
			output.WriteLine(
				loaded.Any(l => l.Facts is not null) ? "The run and the facts agree with the accepted baseline." : "The run agrees with the accepted baseline."
			);
			return ExitCode.Ok;
		}

		if (pending == 0)
			return ExitCode.Failed;
		output.WriteLine();
		output.WriteLine(
			$"{pending} pending. Accept: silk accept {string.Join(" ", loaded.Where(l => l.Standing.Any(st => st.Pending) || (l.Facts?.Standing.Any(st => st.Pending) ?? false)).Select(l => l.Path))} --all{(run is null ? "" : $" --run {run}")}{(loaded.Any(l => l.Facts is not null) ? " --facts" : "")}"
		);
		output.WriteLine("   or a scenario: silk accept <suite> '<scenario or glob>'");
		return ExitCode.Failed;
	}

	/// <summary>
	/// Writes the pending scenarios of a run as the accepted baseline beside the suite: the arguments that are not suites are scenarios (a
	/// key like <c>handling/shouts-once</c>, a suffix such as <c>shouts-once</c>, or a glob with <c>*</c> and <c>**</c>), or <c>--all</c>.
	/// An orphan is deleted. Nothing is accepted that is not pending, and a pattern that matches nothing pending is an error.
	/// </summary>
	public int Accept(IReadOnlyList<string> arguments, bool all, string? run, FactOptions? facts = null, CancellationToken cancellationToken = default)
	{
		var patterns = arguments.Where(a => !IsSuite(a) && !File.Exists(Path.GetFullPath(a, currentDirectory))).ToList();
		if (!TryStand(arguments, run, facts, cancellationToken, out var loaded))
			return ExitCode.Usage;
		if (!all && patterns.Count == 0)
		{
			error.WriteLine(
				"name the scenarios to accept (a key, a suffix or a glob such as 'handling/*'), or pass --all; `silk status` lists what is pending."
			);
			return ExitCode.Usage;
		}

		HashSet<string> used = [];
		var accepted = 0;
		foreach (var l in loaded)
		{
			foreach (var st in l.Standing.Where(st => st.Pending))
			{
				var key = BaselineStore.Key(l.Suite.Name, st.Arm, st.Scenario);
				var hits = all ? ["--all"] : patterns.Where(p => BaselineStore.Matches(p, key)).ToList();
				if (hits.Count == 0)
					continue;
				used.UnionWith(hits);
				var file = BaselineStore.FileOf(l.Baseline, st.Arm, st.Scenario);
				try
				{
					if (st.State == BaselineStore.State.Orphan)
					{
						File.Delete(file);
						output.WriteLine($"removed   {key}  -> {Path.GetRelativePath(currentDirectory, file)}");
					}
					else
					{
						BaselineStore.Write(l.Baseline, l.Suite.Name, st.Arm, st.Scenario, l.Run[(st.Arm, st.Scenario)]);
						output.WriteLine($"accepted  {key}  -> {Path.GetRelativePath(currentDirectory, file)}");
					}

					accepted++;
				}
				catch (Exception e) when (e is IOException or UnauthorizedAccessException)
				{
					error.WriteLine($"could not write {file}: {e.Message}");
					return ExitCode.Io;
				}
			}
		}

		foreach (var l in loaded.Where(l => l.Facts is not null))
		{
			foreach (var st in l.Facts!.Standing.Where(st => st.Pending))
			{
				var key = BaselineStore.Key(l.Suite.Name, null, $"facts/{st.Kind}/{st.Subject}");
				var hits = all ? ["--all"] : patterns.Where(p => BaselineStore.Matches(p, key)).ToList();
				if (hits.Count == 0)
					continue;
				used.UnionWith(hits);
				try
				{
					if (st.State == FactState.Orphan)
					{
						FactStore.Remove(l.Baseline, st.Kind, st.Subject);
						output.WriteLine($"removed   {key}");
					}
					else
					{
						FactStore.Accept(l.Baseline, st.State == FactState.Changed ? st.Diff!.Normalized : st.Current!);
						output.WriteLine($"accepted  {key}  -> {Path.GetRelativePath(currentDirectory, FactStore.PathOf(l.Baseline, st.Kind, st.Subject))}");
					}

					accepted++;
				}
				catch (Exception e) when (e is IOException or UnauthorizedAccessException)
				{
					error.WriteLine($"could not write the facts: {e.Message}");
					return ExitCode.Io;
				}
			}
		}

		var unmatched = patterns.Where(p => !used.Contains(p)).ToList();
		if (unmatched.Count > 0)
		{
			error.WriteLine($"no pending scenario matches {string.Join(", ", unmatched.Select(p => $"'{p}'"))} (an unchanged scenario has nothing to accept).");
			return ExitCode.Usage;
		}

		if (accepted == 0)
			output.WriteLine("Nothing is pending.");
		return ExitCode.Ok;
	}

	private bool TryLoad(string suitePath, out Suite suite, out string directory)
	{
		suite = null!;
		var full = Path.GetFullPath(suitePath, currentDirectory);
		// A suite folder is its own base for relative paths; a suite file's base is the folder it is in.
		directory = Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? currentDirectory;
		try
		{
			suite = SuiteLoader.Load(full);
			return true;
		}
		catch (Exception e) when (e is FormatException or IOException)
		{
			error.WriteLine(e.Message);
			return false;
		}
	}
}
