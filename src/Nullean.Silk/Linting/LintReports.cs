using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Nullean.Silk.Reporting;

namespace Nullean.Silk.Linting;

/// <summary>Renders lint results: a markdown report, a JUnit file, SARIF 2.1.0 and GitHub Actions annotations.</summary>
public static class LintReports
{
	/// <summary>How many findings of each severity there are.</summary>
	/// <param name="subjects">The lint results.</param>
	public static (int Errors, int Warnings, int Notes) Count(IReadOnlyList<LintSubject> subjects) =>
		(subjects.SelectMany(s => s.Findings).Count(f => f.Severity == LintSeverity.Error), subjects.SelectMany(s => s.Findings).Count(
			f => f.Severity == LintSeverity.Warning
		), subjects.SelectMany(s => s.Findings).Count(f => f.Severity == LintSeverity.Note));

	/// <summary>The lowest severity that fails a run: warnings too with <paramref name="strict"/>.</summary>
	/// <param name="strict">Whether warnings fail.</param>
	public static LintSeverity FailsAt(bool strict) => strict ? LintSeverity.Warning : LintSeverity.Error;

	/// <summary>The report as markdown, for the terminal, a file and the step summary.</summary>
	/// <param name="subjects">The lint results.</param>
	/// <param name="strict">Whether warnings fail, which decides the headline.</param>
	public static string Markdown(IReadOnlyList<LintSubject> subjects, bool strict)
	{
		var (errors, warnings, notes) = Count(subjects);
		var failing = subjects.Count(s => s.Has(FailsAt(strict)));
		var sb = new StringBuilder("# silk lint\n\n");
		sb.Append(failing == 0 ? "**Clean**" : $"**{failing} of {subjects.Count} failed**").Append(
			CultureInfo.InvariantCulture,
			$": {errors} error(s), {warnings} warning(s), {notes} note(s) in {subjects.Count} skill(s) and server(s).\n"
		);
		foreach (var subject in subjects)
		{
			sb.Append("\n## ").Append(subject.Kind).Append(' ').Append(subject.Name).Append('\n');
			if (subject.Unreachable is not null)
				sb.Append("\nCould not be inspected: ").Append(subject.Unreachable).Append('\n');
			if (subject.Kind == "server" && subject.Unreachable is null)
				sb.Append(CultureInfo.InvariantCulture, $"\n{subject.Checked} tool(s), about {subject.EstimatedTokens} tokens of definitions.\n");
			if (subject.Findings.Count == 0 && subject.Unreachable is null)
			{
				sb.Append("\nNo findings.\n");
				continue;
			}

			if (subject.Findings.Count == 0)
				continue;
			sb.Append("\n| Severity | Rule | Where | What |\n|---|---|---|---|\n");
			foreach (var f in subject.Findings.OrderBy(f => f.Severity).ThenBy(f => f.Rule, StringComparer.Ordinal))
				sb
					.Append("| ")
					.Append(f.Severity.ToString().ToLowerInvariant())
					.Append(f.Judged ? " (judged)" : "")
					.Append(" | `")
					.Append(f.Rule)
					.Append("` | ")
					.Append(Where(f))
					.Append(" | ")
					.Append(Cell(f.Message))
					.Append(" |\n");
		}

		return sb.ToString();
	}

	private static string Where(LintFinding f)
	{
		var tool = f.Subject.IndexOf("tool ", StringComparison.Ordinal);
		var detail = tool >= 0 ? " " + Cell(f.Subject[tool..]) : "";
		return f.File is null ? Cell(f.Subject) : $"`{f.File}:{f.Line}`" + detail;
	}

	private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

	/// <summary>
	/// JUnit XML: one test case per skill or server, a failure when it has a finding that fails the run. Every finding, failing or not, is
	/// in the test case's output.
	/// </summary>
	/// <param name="subjects">The lint results.</param>
	/// <param name="strict">Whether warnings fail.</param>
	public static string JUnit(IReadOnlyList<LintSubject> subjects, bool strict)
	{
		var fails = FailsAt(strict);
		var suite = new XElement("testsuite", new XAttribute("name", "silk lint"));
		var failures = 0;
		foreach (var subject in subjects)
		{
			var test = new XElement(
				"testcase",
				new XAttribute("classname", "silk.lint." + subject.Kind),
				new XAttribute("name", JUnitReport.Clean(subject.Name)),
				new XAttribute("time", "0.000")
			);
			if (subject.Has(fails))
			{
				failures++;
				var lines = subject.Unreachable is not null ? [subject.Unreachable] : subject.Findings.Where(f => f.Severity <= fails).Select(Line).ToList();
				test.Add(
					new XElement(
						"failure",
						new XAttribute("message", JUnitReport.Clean(lines[0])),
						new XAttribute("type", "silk.lint"),
						JUnitReport.Clean(string.Join("\n", lines))
					)
				);
			}

			test.Add(new XElement("system-out", JUnitReport.Clean(string.Join("\n", subject.Findings.Select(Line)))));
			suite.Add(test);
		}

		suite.SetAttributeValue("tests", subjects.Count.ToString(CultureInfo.InvariantCulture));
		suite.SetAttributeValue("failures", failures.ToString(CultureInfo.InvariantCulture));
		suite.SetAttributeValue("errors", "0");
		suite.SetAttributeValue("skipped", "0");
		var root = new XElement("testsuites", new XAttribute("name", "silk lint"), suite);
		root.SetAttributeValue("tests", subjects.Count.ToString(CultureInfo.InvariantCulture));
		root.SetAttributeValue("failures", failures.ToString(CultureInfo.InvariantCulture));
		return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root + "\n";
	}

	private static string Line(LintFinding f) =>
		$"{f.Severity.ToString().ToLowerInvariant()} {f.Rule}{(f.Judged ? " (judged)" : "")}: {f.Subject}: {f.Message}";

	/// <summary>The findings as a SARIF 2.1.0 log.</summary>
	/// <param name="subjects">The lint results.</param>
	/// <param name="uriOf">The path of a file for the log: relative to the repository, forward slashes.</param>
	/// <param name="version">The silk version.</param>
	public static JsonObject Sarif(IReadOnlyList<LintSubject> subjects, Func<string, string> uriOf, string version)
	{
		List<JsonNode?> results = [];
		foreach (var f in subjects.SelectMany(s => s.Findings))
		{
			var result = new JsonObject
			{
				["ruleId"] = f.Rule,
				["level"] = f.Severity switch
				{
					LintSeverity.Error => "error",
					LintSeverity.Warning => "warning",
					_ => "note",
				},
				["message"] = new JsonObject { ["text"] = $"{f.Subject}: {f.Message}" + (f.Judged ? " (judged by a model)" : "") },
				["partialFingerprints"] = new JsonObject { ["silkLint/v1"] = Fingerprint(f) },
			};
			if (f.File is not null)
				result["locations"] = new JsonArray(new JsonObject
				{
					["physicalLocation"] = new JsonObject
					{
						["artifactLocation"] = new JsonObject { ["uri"] = uriOf(f.File) },
						["region"] = new JsonObject { ["startLine"] = Math.Max(1, f.Line) },
					},
				});
			if (f.Judged)
				result["properties"] = new JsonObject { ["judged"] = true };
			results.Add(result);
		}

		return new JsonObject
		{
			["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
			["version"] = "2.1.0",
			["runs"] = new JsonArray(new JsonObject
			{
				["tool"] = new JsonObject
				{
					["driver"] = new JsonObject
					{
						["name"] = "silk lint",
						["informationUri"] = "https://silk.nullean.net",
						["version"] = version,
						["rules"] = new JsonArray([
							.. LintRules.All.Select(
								r =>
									(JsonNode)new JsonObject
									{
										["id"] = r.Id,
										["name"] = r.Title,
										["shortDescription"] = new JsonObject { ["text"] = r.Title },
										["fullDescription"] = new JsonObject { ["text"] = r.Description },
										["defaultConfiguration"] = new JsonObject
										{
											["level"] = r.Severity switch
											{
												LintSeverity.Error => "error",
												LintSeverity.Warning => "warning",
												_ => "note",
											},
										},
									}
							),
						]),
					},
				},
				["results"] = new JsonArray([.. results]),
			}),
		};
	}

	private static string Fingerprint(LintFinding f) =>
		Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(f.Rule + "\n" + f.Subject + "\n" + f.Message)))[..32];

	/// <summary>The GitHub Actions workflow commands: <c>::error</c>, <c>::warning</c> or <c>::notice</c> per finding.</summary>
	/// <param name="subjects">The lint results.</param>
	/// <param name="fileOf">The file for an annotation, relative to the repository, or null when outside it.</param>
	public static IReadOnlyList<string> Annotations(IReadOnlyList<LintSubject> subjects, Func<string, string?> fileOf)
	{
		List<string> commands = [];
		foreach (var f in subjects.SelectMany(s => s.Findings))
		{
			var level = f.Severity switch
			{
				LintSeverity.Error => "error",
				LintSeverity.Warning => "warning",
				_ => "notice",
			};
			var file = f.File is null ? null : fileOf(f.File);
			var properties = (file is null
				? ""
				: $"file={GitHubActions.EscapeProperty(file)},line={Math.Max(1, f.Line).ToString(CultureInfo.InvariantCulture)},") +
				$"title={GitHubActions.EscapeProperty("silk lint " + f.Rule)}";
			commands.Add($"::{level} {properties}::{GitHubActions.EscapeData($"{f.Subject}: {f.Message}")}");
		}

		return commands;
	}
}
