using System.Text.RegularExpressions;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Judging;
using Nullean.Silk.Linting;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Cli;

internal sealed partial class SilkCli
{
	/// <summary>
	/// Lints skills and the servers of suites with no agent run. Exit 0 when nothing fails (errors, and warnings with <paramref name="strict"/>),
	/// 1 when something does, 2 on bad usage, 3 when a report cannot be written.
	/// </summary>
	public async Task<int> LintAsync(
		IReadOnlyList<string> targets,
		string? judgeKind,
		string? judgeModel,
		string? judgeCache,
		string? specFile,
		string? junitFile,
		string? sarifFile,
		int? maxDefinitionTokens,
		bool strict,
		int timeoutSeconds,
		CancellationToken cancellationToken
	)
	{
		if (targets.Count == 0)
		{
			error.WriteLine("name a skill folder, a folder of skills, or a suite to lint.");
			return ExitCode.Usage;
		}

		if (timeoutSeconds < 1 || maxDefinitionTokens is < 1)
		{
			error.WriteLine("--timeout-seconds and --max-definition-tokens must be at least 1.");
			return ExitCode.Usage;
		}

		IReadOnlyList<string> criteria = [];
		IJudge? judge = null;
		if (judgeKind is not null)
		{
			try
			{
				criteria = SpecJudge.Criteria(specFile is null ? null : Path.GetFullPath(specFile, currentDirectory));
			}
			catch (Exception e) when (e is FormatException or IOException)
			{
				error.WriteLine($"--spec: {e.Message}");
				return ExitCode.Usage;
			}

			try
			{
				var choice = new JudgeChoice(judgeKind, judgeModel, judgeCache);
				var chat = (createChat ?? throw new InvalidOperationException("this build has no chat model.")).Invoke(choice, 4000);
				IJudge inner = new SpecJudge(chat);
				judge = judgeCache is null ? inner : new CachedJudge(inner, $"{SpecJudge.PromptVersion}:{judgeKind}:{chat.Model}", judgeCache);
			}
			catch (InvalidOperationException e)
			{
				error.WriteLine(e.Message);
				return ExitCode.Usage;
			}
		}
		else if (specFile is not null)
		{
			error.WriteLine("--spec is the rubric of --judge; give --judge cli, anthropic or openai as well.");
			return ExitCode.Usage;
		}

		List<string> skillFolders = [];
		List<(Suite Suite, string File, string Directory)> suites = [];
		foreach (var target in targets)
		{
			var full = Path.GetFullPath(target, currentDirectory).TrimEnd(Path.DirectorySeparatorChar);
			var settings = Path.Combine(full, "suite.yaml");
			if (Directory.Exists(full) && File.Exists(Path.Combine(full, "SKILL.md")))
				skillFolders.Add(full);
			else if (File.Exists(full) || (Directory.Exists(full) && (File.Exists(settings) || File.Exists(Path.Combine(full, "suite.yml")))))
			{
				if (!TryLoad(target, out var suite, out var directory))
					return ExitCode.Usage;
				suites.Add((suite, File.Exists(full) ? full : File.Exists(settings) ? settings : Path.Combine(full, "suite.yml"), directory));
			}
			else if (
				Directory.Exists(full) && Directory.GetDirectories(full).Where(d => File.Exists(Path.Combine(d, "SKILL.md"))).ToList() is { Count: > 0 } found
			)
				skillFolders.AddRange(found.Order(StringComparer.Ordinal));
			else
			{
				error.WriteLine($"{target} is not a skill folder (no SKILL.md), a folder of skills, or a suite.");
				return ExitCode.Usage;
			}
		}

		foreach (var (suite, _, directory) in suites)
			skillFolders.AddRange(
				(suite.Skills ?? []).Concat((suite.Arms ?? new Dictionary<string, IReadOnlyList<string>>()).Values.SelectMany(a => a)).Select(
					s => Path.GetFullPath(s, directory).TrimEnd(Path.DirectorySeparatorChar)
				)
			);
		skillFolders = [.. skillFolders.Distinct(StringComparer.Ordinal)];

		var subjects = new List<LintSubject>();
		foreach (var folder in skillFolders)
		{
			var subject = SkillLint.Check(folder, RepoPath(folder));
			if (judge is not null)
				subject = await JudgeSkillAsync(subject, folder, RepoPath(folder), judge, criteria, cancellationToken).ConfigureAwait(false);
			subjects.Add(subject);
		}

		var serverTasks = suites
			.SelectMany(s => s.Suite.Mcp.Select(m => (Server: m, s.File, s.Directory)))
			.Select(x => InspectAsync(x.Server, x.File, x.Directory, maxDefinitionTokens, timeoutSeconds, cancellationToken))
			.ToList();
		subjects.AddRange(await Task.WhenAll(serverTasks).ConfigureAwait(false));

		var report = LintReports.Markdown(subjects, strict);
		output.Write(report);
		GitHubActions.Publish(environment, output, error, LintReports.Annotations(subjects, path => path), report);

		var version = typeof(SilkCli)
			.Assembly
			.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
			.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
			.FirstOrDefault()?.InformationalVersion ?? "unknown";
		try
		{
			if (junitFile is not null)
				WriteFile(junitFile, LintReports.JUnit(subjects, strict));
			if (sarifFile is not null)
				WriteFile(
					sarifFile,
					LintReports.Sarif(subjects, path => path, version).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
				);
		}
		catch (IOException e)
		{
			error.WriteLine(e.Message);
			return ExitCode.Io;
		}

		return subjects.Any(s => s.Has(LintReports.FailsAt(strict))) ? ExitCode.Failed : ExitCode.Ok;
	}

	private void WriteFile(string path, string text)
	{
		var full = Path.GetFullPath(path, currentDirectory);
		Directory.CreateDirectory(Path.GetDirectoryName(full)!);
		File.WriteAllText(full, text);
		output.WriteLine($"wrote {full}");
	}

	private async Task<LintSubject> InspectAsync(
		McpServerSpec server,
		string suiteFile,
		string suiteDirectory,
		int? maxDefinitionTokens,
		int timeoutSeconds,
		CancellationToken cancellationToken
	)
	{
		var file = RepoPath(suiteFile);
		var line = DeclarationLine(suiteFile, server.Name);
		try
		{
			var surface = await McpInspector.InspectAsync(
				server,
				suiteDirectory,
				environment,
				TimeSpan.FromSeconds(timeoutSeconds),
				createLinkHandler?.Invoke(),
				cancellationToken
			).ConfigureAwait(false);
			return ServerLint.Check(surface, file, line, maxDefinitionTokens);
		}
		catch (McpInspectException e)
		{
			return new LintSubject(
				"server",
				server.Name,
				file,
				[new LintFinding(LintRules.Unreachable, LintSeverity.Error, $"server {server.Name}", e.Message, file, line)],
				0,
				null,
				e.Message
			);
		}
	}

	/// <summary>The line in a suite file where <paramref name="server"/> is declared under <c>mcp:</c>, or 1.</summary>
	private static int DeclarationLine(string suiteFile, string server)
	{
		try
		{
			var lines = File.ReadAllLines(suiteFile);
			var pattern = new Regex(@"^\s+" + Regex.Escape(server) + @"\s*:");
			var inMcp = false;
			for (var i = 0; i < lines.Length; i++)
			{
				if (lines[i].TrimStart().StartsWith("mcp:", StringComparison.Ordinal))
					inMcp = true;
				else if (inMcp && pattern.IsMatch(lines[i]))
					return i + 1;
			}
		}
		catch (IOException)
		{
			// a suite that was just read; a line is a nicety
		}

		return 1;
	}

	private static async Task<LintSubject> JudgeSkillAsync(
		LintSubject subject,
		string folder,
		string displayFolder,
		IJudge judge,
		IReadOnlyList<string> criteria,
		CancellationToken cancellationToken
	)
	{
		var name = $"skill {subject.Name}";
		var file = displayFolder + "/SKILL.md";
		if (subject.Findings.Any(f => f.Severity == LintSeverity.Error))
			return subject with
			{
				Findings =
				[
					.. subject.Findings,
					new LintFinding("skill/spec", LintSeverity.Note, name, "not judged against the specification: fix the errors above first.", file)
				],
			};

		var verdict = await judge.GradeAsync(
			new JudgeRequest(SpecJudge.Material(folder), criteria),
			new Transcript("", [], null, false, null),
			cancellationToken
		).ConfigureAwait(false);
		List<LintFinding> judged = [];
		if (verdict.Criteria is null)
			judged.Add(
				new LintFinding("skill/spec", LintSeverity.Error, name, $"the judge did not give a usable answer: {verdict.Reasons}", file, 1, Judged: true)
			);
		else
		{
			foreach (var c in verdict.Criteria.Where(c => c.Outcome != CriterionOutcome.Pass))
			{
				var quote = c.Evidence.Length == 0 ? "" : $" Quoted: \"{JudgeFormat.Trim(c.Evidence, 200)}\"";
				judged.Add(
					c.Outcome == CriterionOutcome.Fail
						? new LintFinding("skill/spec", LintSeverity.Error, name, $"not met: {c.Criterion.TrimEnd('.')}.{quote}", file, 1, Judged: true)
						: new LintFinding(
							"skill/spec",
							LintSeverity.Note,
							name,
							$"could not be judged (no quote silk could verify): {c.Criterion}",
							file,
							1,
							Judged: true
						)
				);
			}
		}

		return subject with { Findings = [.. subject.Findings, .. judged] };
	}
}
