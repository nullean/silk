using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nullean.Silk.Reporting;

namespace Nullean.Silk.Freshness;

/// <summary>
/// Freshness findings as SARIF 2.1.0 (what GitHub code scanning and most editors read) and as GitHub Actions annotations. A finding's
/// location is free text from the agent ("SKILL.md step 2; references/api.md Search"), so the file is the first Markdown file named
/// in it that exists in the skill and holds something the claim quotes (else the first one named), and the line is the first one holding something the claim quotes in backticks or an
/// <c>HTTP /path</c>: found by looking, never guessed, and line 1 when nothing matches.
/// </summary>
public static partial class FreshnessReports
{
	/// <summary>The SARIF rule for a stale claim.</summary>
	public const string StaleRule = "silk.freshness.stale";

	/// <summary>The SARIF rule for a cited page that has moved.</summary>
	public const string MovedRule = "silk.freshness.moved";

	/// <summary>The SARIF rule for a claim that could not be verified.</summary>
	public const string UnverifiableRule = "silk.freshness.unverifiable";

	/// <summary>Where in a skill a finding points.</summary>
	/// <param name="File">The file, relative to the skill folder with forward slashes.</param>
	/// <param name="Line">The 1-based line.</param>
	public sealed record Spot(string File, int Line);

	/// <summary>Finds the file and line a finding points at.</summary>
	/// <param name="skillDirectory">The skill folder on disk.</param>
	/// <param name="finding">The finding.</param>
	public static Spot Locate(string skillDirectory, FreshnessFinding finding)
	{
		List<string> files = [];
		foreach (var token in TokenSplit().Split(finding.Location))
		{
			var candidate = token.Trim().Trim('`', '"', '\'', ':', '.', '#').Replace('\\', '/');
			if (
				candidate.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !candidate.Contains("..", StringComparison.Ordinal) &&
				!files.Contains(candidate) && File.Exists(Path.Combine(skillDirectory, candidate))
			)
				files.Add(candidate);
		}

		if (files.Count == 0)
			files.Add("SKILL.md");
		var needles = Needles(finding.Claim);
		foreach (var file in files)
		{
			var path = Path.Combine(skillDirectory, file);
			if (needles.Count == 0 || !File.Exists(path))
				continue;
			var lines = File.ReadAllLines(path);
			for (var i = 0; i < lines.Length; i++)
				if (needles.Any(n => lines[i].Contains(n, StringComparison.OrdinalIgnoreCase)))
					return new Spot(file, i + 1);
		}

		return new Spot(files[0], 1);
	}

	/// <summary>What a claim quotes that can be looked up in the skill: backticked text, and <c>METHOD /path</c> pairs.</summary>
	internal static List<string> Needles(string claim)
	{
		List<string> needles = [];
		foreach (Match m in Backticked().Matches(claim))
			if (m.Groups[1].Value.Trim() is { Length: >= 3 } text)
				needles.Add(text);
		foreach (Match m in MethodPath().Matches(claim))
			needles.Add(m.Value);
		return [.. needles.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length)];
	}

	/// <summary>The findings as a SARIF 2.1.0 log.</summary>
	/// <param name="skills">The skills' outcomes, each with its folder in <see cref="SkillFreshness.Directory"/>.</param>
	/// <param name="uriOf">The path of a file for the log: relative to the repository, forward slashes.</param>
	/// <param name="includeUnverifiable">Also report claims that could not be verified, as notes.</param>
	/// <param name="version">The silk version.</param>
	public static JsonObject Sarif(IReadOnlyList<SkillFreshness> skills, Func<string, string> uriOf, bool includeUnverifiable, string version)
	{
		List<JsonNode?> results = [];
		List<JsonNode?> notifications = [];
		foreach (var skill in skills)
		{
			if (skill.Findings is null)
			{
				notifications.Add(new JsonObject
				{
					["level"] = "error",
					["message"] = new JsonObject { ["text"] = $"{skill.Name}: the freshness check could not run (exit code {skill.ExitCode}); see the log." },
				});
				continue;
			}

			foreach (var finding in skill.Findings)
			{
				var rule = finding.Verdict switch
				{
					FreshnessVerdict.Stale => StaleRule,
					FreshnessVerdict.Moved => MovedRule,
					FreshnessVerdict.Unverifiable when includeUnverifiable => UnverifiableRule,
					_ => null,
				};
				if (rule is null)
					continue;
				var spot = skill.Directory is null ? new Spot("SKILL.md", 1) : Locate(skill.Directory, finding);
				var uri = uriOf(skill.Directory is null ? spot.File : Path.Combine(skill.Directory, spot.File));
				var result = new JsonObject
				{
					["ruleId"] = rule,
					["level"] = rule switch
					{
						StaleRule => "error",
						MovedRule => "warning",
						_ => "note"
					},
					["message"] = new JsonObject { ["text"] = Message(skill.Name, finding) },
					["locations"] = new JsonArray(new JsonObject
					{
						["physicalLocation"] = new JsonObject
						{
							["artifactLocation"] = new JsonObject { ["uri"] = uri },
							["region"] = new JsonObject { ["startLine"] = spot.Line },
						},
					}),
					["partialFingerprints"] = new JsonObject { ["silkClaim/v1"] = Fingerprint(skill.Name, finding.Claim) },
					["properties"] = new JsonObject { ["skill"] = skill.Name, ["docUrl"] = finding.DocUrl, ["quote"] = finding.Quote },
				};
				if (finding.Accepted is not null)
					result["suppressions"] = new JsonArray(new JsonObject { ["kind"] = "external", ["justification"] = finding.Accepted });
				results.Add(result);
			}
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
						["name"] = "silk freshness",
						["informationUri"] = "https://silk.nullean.net",
						["version"] = version,
						["rules"] = new JsonArray(
							Rule(
								StaleRule,
								"Stale claim",
								"A skill says something the current Elastic documentation contradicts, shown by a quote silk found in the documentation."
							),
							Rule(MovedRule, "Moved source", "A page the skill cites as a source now answers at another address."),
							Rule(UnverifiableRule, "Unverifiable claim", "A skill's claim could not be confirmed or contradicted from the documentation.")
						),
					},
				},
				["invocations"] = new JsonArray(new JsonObject
				{
					["executionSuccessful"] = notifications.Count == 0,
					["toolExecutionNotifications"] = new JsonArray([.. notifications]),
				}),
				["results"] = new JsonArray([.. results]),
			}),
		};
	}

	/// <summary>The <c>::error</c> annotations for the stale claims that are not accepted, a <c>::warning</c> for each cited page that moved, and a <c>::error</c> for a skill that could not be checked.</summary>
	/// <param name="skills">The skills' outcomes.</param>
	/// <param name="fileOf">The file for an annotation: relative to the repository, or null when outside it.</param>
	public static IReadOnlyList<string> Annotations(IReadOnlyList<SkillFreshness> skills, Func<string, string?> fileOf)
	{
		List<string> commands = [];
		foreach (var skill in skills)
		{
			if (skill.Findings is null)
			{
				commands.Add(
					$"::error title={GitHubActions.EscapeProperty("silk freshness " + skill.Name)}::{GitHubActions.EscapeData("the freshness check could not run; see the log.")}"
				);
				continue;
			}

			foreach (var finding in skill.Findings.Where(
				f => (f.Verdict == FreshnessVerdict.Stale && f.Accepted is null) || f.Verdict == FreshnessVerdict.Moved
			))
			{
				var spot = skill.Directory is null ? new Spot("SKILL.md", 1) : Locate(skill.Directory, finding);
				var file = fileOf(skill.Directory is null ? spot.File : Path.Combine(skill.Directory, spot.File));
				var properties = (file is null ? "" : $"file={GitHubActions.EscapeProperty(file)},line={spot.Line.ToString(CultureInfo.InvariantCulture)},") +
					$"title={GitHubActions.EscapeProperty("silk freshness: " + skill.Name + (finding.Verdict == FreshnessVerdict.Moved ? " cites a moved page" : " is stale"))}";
				commands.Add(
					$"::{(finding.Verdict == FreshnessVerdict.Moved ? "warning" : "error")} {properties}::{GitHubActions.EscapeData(Message(skill.Name, finding))}"
				);
			}
		}

		return commands;
	}

	private static string Message(string skill, FreshnessFinding finding)
	{
		var sb = new StringBuilder();
		sb.Append(skill).Append(": ").Append(finding.Claim);
		if (finding.Explanation.Length > 0)
			sb.Append(" - ").Append(finding.Explanation);
		if (finding.Quote is not null && finding.Verdict != FreshnessVerdict.Unverifiable)
			sb.Append(" Docs: \"").Append(finding.Quote.ReplaceLineEndings(" ")).Append('"');
		if (finding.DocUrl is not null)
			sb.Append(" (").Append(finding.DocUrl).Append(')');
		return sb.ToString();
	}

	private static JsonObject Rule(string id, string name, string description) =>
		new() { ["id"] = id, ["name"] = name, ["shortDescription"] = new JsonObject { ["text"] = description } };

	/// <summary>Stable across runs for the same skill and claim wording, so code scanning tracks one alert, not a new one each week.</summary>
	private static string Fingerprint(string skill, string claim) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(skill + "\n" + FreshnessCheck.Normalize(claim))))[..32].ToLowerInvariant();

	[GeneratedRegex(@"[\s;,()\[\]]+")]
	private static partial Regex TokenSplit();

	[GeneratedRegex("`([^`]+)`")]
	private static partial Regex Backticked();

	[GeneratedRegex(@"\b(?:GET|POST|PUT|PATCH|DELETE|HEAD)\s+(?:[a-z]+:)?/[^\s`'""),;]+")]
	private static partial Regex MethodPath();
}
