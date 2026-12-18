using System.Text;

namespace Nullean.Silk.Reporting;

/// <summary>
/// What silk emits when it runs inside GitHub Actions (detected from <c>GITHUB_ACTIONS=true</c>): one <c>::error</c> annotation per failed
/// scenario, and the markdown report appended to the job's step summary (<c>GITHUB_STEP_SUMMARY</c>). Nothing here reads a secret, and the
/// report it publishes is the one silk already writes, which never holds one.
/// </summary>
public static class GitHubActions
{
	/// <summary>GitHub caps a step summary at 1 MiB; stay under it.</summary>
	internal const int MaxSummaryBytes = 900_000;

	/// <summary>Whether this process runs in GitHub Actions.</summary>
	/// <param name="environment">Reads an environment variable.</param>
	public static bool IsActive(Func<string, string?> environment) => string.Equals(environment("GITHUB_ACTIONS"), "true", StringComparison.Ordinal);

	/// <summary>The <c>::error</c> workflow commands for the failed scenarios of a run, one per failed trial, each pointing at the file <paramref name="fileOf"/> gives for it.</summary>
	/// <param name="suiteName">The suite's name.</param>
	/// <param name="arm">The arm, or null.</param>
	/// <param name="fileOf">The file to annotate for a result (null for none), relative to the workspace: a scenario's own file in a suite folder.</param>
	/// <param name="results">Every result of the run.</param>
	public static IReadOnlyList<string> Annotations(string suiteName, string? arm, Func<ScenarioResult, string?> fileOf, IReadOnlyList<ScenarioResult> results)
	{
		var repeated = results.Any(r => r.Trial > 1);
		List<string> commands = [];
		foreach (var result in results.Where(r => !r.Pass))
		{
			var label = $"{suiteName}{(arm is null ? "" : $" [{arm}]")}: {result.ScenarioId}{(repeated ? $" (trial {result.Trial})" : "")}";
			var file = fileOf(result);
			var properties = (file is null ? "" : $"file={EscapeProperty(file)},") + $"title={EscapeProperty("silk " + label)}";
			var message = string.Join("\n", Failures.Lines(result));
			commands.Add($"::error {properties}::{EscapeData(message)}");
		}

		return commands;
	}

	/// <summary>
	/// Writes the annotations to <paramref name="output"/> and appends <paramref name="markdown"/> to the step summary file, when running in
	/// GitHub Actions. Returns whether it ran there. A summary file that cannot be written is reported on <paramref name="error"/> and
	/// does not fail the run.
	/// </summary>
	/// <param name="environment">Reads an environment variable.</param>
	/// <param name="output">Where workflow commands go: standard output.</param>
	/// <param name="error">Where a problem with the summary file is reported.</param>
	/// <param name="annotations">The commands from <see cref="Annotations"/>.</param>
	/// <param name="markdown">The report to append to the step summary.</param>
	public static bool Publish(Func<string, string?> environment, TextWriter output, TextWriter error, IReadOnlyList<string> annotations, string markdown)
	{
		if (!IsActive(environment))
			return false;
		foreach (var command in annotations)
			output.WriteLine(command);
		if (environment("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
		{
			try
			{
				File.AppendAllText(summary, Truncate(markdown) + "\n");
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				error.WriteLine($"could not append the report to the step summary: {e.Message}");
			}
		}

		return true;
	}

	/// <summary>The suite file relative to the repository (<c>GITHUB_WORKSPACE</c>) with forward slashes, or null when it is outside it.</summary>
	/// <param name="environment">Reads an environment variable.</param>
	/// <param name="suiteFullPath">The suite file's full path.</param>
	public static string? RelativeToWorkspace(Func<string, string?> environment, string suiteFullPath)
	{
		if (environment("GITHUB_WORKSPACE") is not { Length: > 0 } workspace)
			return null;
		var relative = Path.GetRelativePath(workspace, suiteFullPath);
		return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative.Replace('\\', '/');
	}

	private static string Truncate(string markdown)
	{
		if (Encoding.UTF8.GetByteCount(markdown) <= MaxSummaryBytes)
			return markdown;
		var cut = markdown[..Math.Min(markdown.Length, MaxSummaryBytes / 4)];
		while (Encoding.UTF8.GetByteCount(cut) > MaxSummaryBytes - 200)
			cut = cut[..(cut.Length * 9 / 10)];
		return cut + "\n\n_The report was cut to fit GitHub's step summary limit; the full report.md is in the run folder._";
	}

	/// <summary>A <c>::warning</c> workflow command, for something that did not work but must not fail the job.</summary>
	/// <param name="title">The annotation's title.</param>
	/// <param name="message">What happened.</param>
	public static string Warning(string title, string message) => $"::warning title={EscapeProperty(title)}::{EscapeData(message)}";

	/// <summary>The escaping workflow commands need in a message.</summary>
	internal static string EscapeData(string value) =>
		value.Replace("%", "%25", StringComparison.Ordinal).Replace("\r", "%0D", StringComparison.Ordinal).Replace("\n", "%0A", StringComparison.Ordinal);

	/// <summary>The escaping workflow commands need in a property: the message's, plus the separators.</summary>
	internal static string EscapeProperty(string value) =>
		EscapeData(value).Replace(":", "%3A", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal);
}
