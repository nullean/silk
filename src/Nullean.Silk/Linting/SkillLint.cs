using System.Text.RegularExpressions;
using Nullean.Silk.Scoring;
using Nullean.Silk.Yaml;

namespace Nullean.Silk.Linting;

/// <summary>
/// Checks a skill's folder against the agentskills.io specification and Claude's authoring guidance with no model: the frontmatter, the
/// name and description limits, the files SKILL.md points at, and its size. The rules and where each comes from are in <see cref="LintRules.Skill"/>.
/// </summary>
public static partial class SkillLint
{
	/// <summary>The most lines SKILL.md may have before <c>skill/body-long</c> warns.</summary>
	public const int MaxBodyLines = 500;

	/// <summary>The most characters a description may have.</summary>
	public const int MaxDescription = 1024;

	/// <summary>The most characters a name may have.</summary>
	public const int MaxName = 64;

	/// <summary>The most characters a compatibility note may have.</summary>
	public const int MaxCompatibility = 500;

	/// <summary>A description shorter than this draws <c>skill/description-short</c>.</summary>
	public const int ShortDescription = 40;

	[GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*$")]
	private static partial Regex ValidName();

	[GeneratedRegex(@"</?[A-Za-z][^>]*>")]
	private static partial Regex XmlTag();

	[GeneratedRegex(@"\]\(\s*<?([^)\s>]+)>?(?:\s+""[^""]*"")?\s*\)")]
	private static partial Regex MarkdownLink();

	[GeneratedRegex(@"`((?:references|scripts|assets)/[^`\s]+)`")]
	private static partial Regex CodePath();

	[GeneratedRegex(@"\b(?:references|scripts|assets)\\\w")]
	private static partial Regex WindowsPath();

	/// <summary>Lints the skill in <paramref name="folder"/>.</summary>
	/// <param name="folder">The skill's folder.</param>
	/// <param name="displayPath">The path findings give for SKILL.md (as the user named it); defaults to the folder.</param>
	public static LintSubject Check(string folder, string? displayPath = null)
	{
		var trimmed = folder.TrimEnd('/', '\\');
		var name = Path.GetFileName(trimmed);
		var subject = $"skill {name}";
		var file = (displayPath ?? trimmed).TrimEnd('/', '\\') + "/SKILL.md";
		var skillMd = Path.Combine(trimmed, "SKILL.md");
		List<LintFinding> findings = [];
		if (!File.Exists(skillMd))
		{
			findings.Add(new LintFinding("skill/missing-skill-md", LintSeverity.Error, subject, $"{name} holds no SKILL.md.", displayPath ?? trimmed));
			return new LintSubject("skill", name, trimmed, findings, 1, null);
		}

		var lines = File.ReadAllText(skillMd).ReplaceLineEndings("\n").Split('\n');

		LintFinding Find(string rule, LintSeverity severity, string message, int line = 1) => new(rule, severity, subject, message, file, line);

		var close = -1;
		if (lines.Length == 0 || lines[0].Trim() != "---")
			findings.Add(Find("skill/frontmatter-missing", LintSeverity.Error, "SKILL.md does not begin with --- frontmatter."));
		else
		{
			for (var i = 1; i < lines.Length; i++)
			{
				if (lines[i].Trim() == "---")
				{
					close = i;
					break;
				}
			}

			if (close < 0)
				findings.Add(Find("skill/frontmatter-missing", LintSeverity.Error, "the frontmatter opened with --- is never closed."));
		}

		if (close > 0)
			CheckFrontmatter(string.Join('\n', lines[1..close]), name, Find, findings);

		var bodyStart = close > 0 ? close + 1 : 0;
		if (lines.Length - bodyStart > MaxBodyLines)
			findings.Add(
				Find(
					"skill/body-long",
					LintSeverity.Warning,
					$"SKILL.md has {lines.Length - bodyStart} lines after the frontmatter; keep it under {MaxBodyLines} and move detail into references/.",
					bodyStart + MaxBodyLines + 1
				)
			);

		CheckBody(trimmed, lines, bodyStart, Find, findings);
		return new LintSubject("skill", name, trimmed, findings, 1, SkillFootprint.EstimateTokens([trimmed]));
	}

	private delegate LintFinding Make(string rule, LintSeverity severity, string message, int line = 1);

	private static void CheckFrontmatter(string yaml, string folderName, Make find, List<LintFinding> findings)
	{
		YamlMap? map;
		try
		{
			map = YamlText.Parse(yaml) as YamlMap;
		}
		catch (FormatException e)
		{
			findings.Add(find("skill/frontmatter-invalid", LintSeverity.Error, $"the frontmatter is not valid YAML: {e.Message}", 2));
			return;
		}

		if (map is null)
		{
			findings.Add(find("skill/frontmatter-invalid", LintSeverity.Error, "the frontmatter is not a mapping of fields.", 2));
			return;
		}

		// the frontmatter starts on line 2 of the file, so a node's line in the parsed text is one less than its line in the file
		int LineOf(string key) => (map[key]?.Line ?? 1) + 1;

		var name = (map["name"] as YamlScalar)?.Value;
		if (string.IsNullOrWhiteSpace(name))
			findings.Add(find("skill/name-missing", LintSeverity.Error, "the frontmatter has no name.", 2));
		else
		{
			if (name.Length > MaxName)
				findings.Add(
					find("skill/name-invalid", LintSeverity.Error, $"the name '{name}' is {name.Length} characters; the most is {MaxName}.", LineOf("name"))
				);
			if (XmlTag().IsMatch(name))
				findings.Add(find("skill/name-invalid", LintSeverity.Error, $"the name '{name}' contains an XML tag.", LineOf("name")));
			else if (!ValidName().IsMatch(name))
				findings.Add(
					find(
						"skill/name-invalid",
						LintSeverity.Error,
						$"the name '{name}' must be lowercase letters, digits and single hyphens, not starting or ending with a hyphen.",
						LineOf("name")
					)
				);
			if (name.Contains("anthropic", StringComparison.OrdinalIgnoreCase) || name.Contains("claude", StringComparison.OrdinalIgnoreCase))
				findings.Add(
					find("skill/name-invalid", LintSeverity.Error, $"the name '{name}' contains a reserved word (anthropic or claude).", LineOf("name"))
				);
			if (!string.Equals(name, folderName, StringComparison.Ordinal))
				findings.Add(find("skill/name-mismatch", LintSeverity.Error, $"the name '{name}' differs from the folder '{folderName}'.", LineOf("name")));
		}

		var description = (map["description"] as YamlScalar)?.Value;
		if (string.IsNullOrWhiteSpace(description))
			findings.Add(
				find(
					"skill/description-missing",
					LintSeverity.Error,
					"the frontmatter has no description, or it is empty.",
					map["description"] is null ? 2 : LineOf("description")
				)
			);
		else
		{
			var line = LineOf("description");
			if (description.Length > MaxDescription)
				findings.Add(
					find(
						"skill/description-too-long",
						LintSeverity.Error,
						$"the description is {description.Length} characters; the most is {MaxDescription}.",
						line
					)
				);
			if (XmlTag().IsMatch(description))
				findings.Add(find("skill/description-xml", LintSeverity.Error, "the description contains an XML tag.", line));
			if (description.Trim().Length < ShortDescription)
				findings.Add(
					find(
						"skill/description-short",
						LintSeverity.Warning,
						$"the description is {description.Trim().Length} characters; say what the skill does and when to use it.",
						line
					)
				);
		}

		if ((map["compatibility"] as YamlScalar)?.Value is { Length: > MaxCompatibility } compatibility)
			findings.Add(
				find(
					"skill/compatibility-too-long",
					LintSeverity.Error,
					$"compatibility is {compatibility.Length} characters; the most is {MaxCompatibility}.",
					LineOf("compatibility")
				)
			);
	}

	private static void CheckBody(string folder, string[] lines, int bodyStart, Make find, List<LintFinding> findings)
	{
		var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		var fenced = false;
		HashSet<string> reported = [with(StringComparer.Ordinal)];
		for (var i = bodyStart; i < lines.Length; i++)
		{
			var line = lines[i];
			if (line.TrimStart().StartsWith("```", StringComparison.Ordinal) || line.TrimStart().StartsWith("~~~", StringComparison.Ordinal))
			{
				fenced = !fenced;
				continue;
			}

			if (WindowsPath().IsMatch(line))
				findings.Add(find("skill/windows-path", LintSeverity.Warning, "a path uses backslashes; use forward slashes.", i + 1));
			if (fenced)
				continue; // an example, not a promise that the file exists
			foreach (var target in MarkdownLink().Matches(line).Select(m => m.Groups[1].Value).Concat(CodePath().Matches(line).Select(m => m.Groups[1].Value)))
			{
				var path = Relative(target);
				if (path is null || !reported.Add(path))
					continue;
				var full = Path.GetFullPath(path, folder);
				if (!full.StartsWith(root, StringComparison.Ordinal) && full != root.TrimEnd(Path.DirectorySeparatorChar))
					findings.Add(find("skill/reference-outside", LintSeverity.Error, $"'{path}' points outside the skill's folder.", i + 1));
				else if (!File.Exists(full) && !Directory.Exists(full))
					findings.Add(find("skill/reference-missing", LintSeverity.Error, $"'{path}' does not exist.", i + 1));
			}
		}
	}

	/// <summary>The relative file path a link or code span names, or null when it is a URL, an anchor, a placeholder or an absolute path.</summary>
	private static string? Relative(string target)
	{
		if (
			target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || target.StartsWith(
				'#'
			) || target.StartsWith('/')
		)
			return null;
		if (target.IndexOfAny(['{', '}', '<', '>', '*', '$']) >= 0)
			return null;
		var end = target.IndexOfAny(['#', '?']);
		var path = (end >= 0 ? target[..end] : target).TrimEnd('.', ',', ';', ':');
		return path.Length == 0 ? null : path;
	}
}
