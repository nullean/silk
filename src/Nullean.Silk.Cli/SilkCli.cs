using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Running;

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

/// <summary>The commands, with their inputs and outputs injected so tests can drive them.</summary>
internal sealed class SilkCli(
	TextWriter output,
	TextWriter error,
	string currentDirectory,
	Func<string, string?> environment,
	Func<string, IAgentRunner?> createAgent,
	Func<IJudge> createJudge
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
	public async Task<int> RunAsync(string suitePath, string agentName, string? scenarioId, string? outputDirectory, CancellationToken cancellationToken)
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

		var runner = new TrialRunner(agent, createJudge(), environment, output);
		List<ScenarioResult> results = [];
		foreach (var scenario in scenarios)
		{
			output.WriteLine($"=== {scenario.Id} ===");
			var result = await runner.RunAsync(suite, suiteDirectory, scenario, cancellationToken).ConfigureAwait(false);
			results.Add(result);
			if (result.StructuralViolations.Count > 0)
				output.WriteLine($"  structural violation(s): {string.Join("; ", result.StructuralViolations)}");
			output.WriteLine($"  {(result.Pass ? "PASS" : "FAIL")}: {result.Verdict.Reasons}");
		}

		var directory = outputDirectory ?? Path.Combine(currentDirectory, ".silk", "runs", $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}");
		try
		{
			Directory.CreateDirectory(directory);
			foreach (var result in results)
				File.WriteAllText(Path.Combine(directory, result.ScenarioId + ".transcript.jsonl"), result.Transcript.RawOutput);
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
		if (results.Any(r => r.Transcript.RunFailed && r.Transcript.FinalAnswer is null))
			return ExitCode.Io;
		return results.All(r => r.Pass) ? ExitCode.Ok : ExitCode.Failed;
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
