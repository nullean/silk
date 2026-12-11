using System.Globalization;
using System.Text;

namespace Nullean.Silk.Freshness;

/// <summary>A fix the agent proposes for a stale claim: this text of the skill's file, replaced by that.</summary>
/// <param name="File">The file, relative to the skill folder with forward slashes.</param>
/// <param name="Old">The exact text to replace; it must occur once in the file.</param>
/// <param name="New">What replaces it.</param>
public sealed record SuggestedEdit(string File, string Old, string New);

/// <summary>
/// Turns the agent's suggested edits into a unified diff that <c>git apply</c> takes. An edit is only believed after silk has looked: the
/// file is inside the skill, the old text is really there exactly once, and no two edits overlap. Nothing is ever written into the
/// skill: the result is a patch for a person (or a pull request) to review.
/// </summary>
public static class FreshnessPatch
{
	/// <summary>The longest old or new text accepted: a suggestion is a correction, not a rewrite.</summary>
	public const int MaxEditCharacters = 2000;

	/// <summary>Lines of context around a change.</summary>
	private const int Context = 3;

	/// <summary>
	/// Checks every suggested edit against the skill's files. A stale finding keeps a valid edit; a finding whose edit is not valid keeps
	/// the finding and loses the edit, with a note saying why. An edit on any other verdict is dropped: a claim silk did not verify as
	/// stale is not something to rewrite.
	/// </summary>
	/// <param name="skillDirectory">The skill folder.</param>
	/// <param name="findings">The findings, with the agent's edits.</param>
	public static IReadOnlyList<FreshnessFinding> VerifyEdits(string skillDirectory, IReadOnlyList<FreshnessFinding> findings)
	{
		List<FreshnessFinding> result = [];
		List<(string File, int Start, int End)> taken = [];
		foreach (var finding in findings)
		{
			if (finding.Edit is null)
			{
				result.Add(finding);
				continue;
			}

			var (edit, why) = Check(skillDirectory, finding, taken);
			result.Add(
				edit is null ? finding with { Edit = null, Note = Join(finding.Note, why ?? "the suggested edit was dropped.") } : finding with { Edit = edit }
			);
		}

		return result;
	}

	/// <summary>The patch for every valid, accepted-or-not stale finding's edit across skills, and what was left out.</summary>
	/// <param name="skills">Each skill's outcome; its folder is in <see cref="SkillFreshness.Directory"/>.</param>
	/// <param name="pathOf">The path of a skill file for the patch: relative to the repository, forward slashes.</param>
	public static (string Patch, int Edits, int Files) Build(IReadOnlyList<SkillFreshness> skills, Func<string, string> pathOf)
	{
		var patch = new StringBuilder();
		var edits = 0;
		var files = 0;
		foreach (var skill in skills.Where(s => s.Findings is not null && s.Directory is not null))
			foreach (var group in skill.Findings!.Where(f => f.Edit is not null && f.Verdict == FreshnessVerdict.Stale && f.Accepted is null).GroupBy(
				f => f.Edit!.File,
				StringComparer.Ordinal
			))
			{
				var full = Path.Combine(skill.Directory!, group.Key);
				var text = File.ReadAllText(full);
				var diff = FileDiff(pathOf(full), text, [.. group.Select(f => f.Edit!)]);
				if (diff is null)
					continue;
				patch.Append(diff);
				edits += group.Count();
				files++;
			}

		return (patch.ToString(), edits, files);
	}

	private static (SuggestedEdit? Edit, string? Why) Check(string skillDirectory, FreshnessFinding finding, List<(string File, int Start, int End)> taken)
	{
		var edit = finding.Edit!;
		if (finding.Verdict != FreshnessVerdict.Stale)
			return (null, "a suggested edit was dropped: the claim is not verified stale.");
		var file = edit.File.Trim().Replace('\\', '/');
		var old = edit.Old.Trim('\r', '\n');
		var replacement = edit.New.Trim('\r', '\n');
		if (
			file.Length == 0 || file.StartsWith('/') || file.Contains("..", StringComparison.Ordinal) ||
			!file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
		)
			return (null, $"the suggested edit was dropped: '{file}' is not a Markdown file inside the skill.");
		var path = Path.Combine(skillDirectory, file);
		if (!File.Exists(path))
			return (null, $"the suggested edit was dropped: {file} does not exist in the skill.");
		if (old.Length == 0 || old.Length > MaxEditCharacters || replacement.Length > MaxEditCharacters)
			return (null, $"the suggested edit was dropped: the old text must be 1 to {MaxEditCharacters} characters and the new text at most that.");
		if (old == replacement)
			return (null, "the suggested edit was dropped: it changes nothing.");
		var text = File.ReadAllText(path);
		if (text.Contains('\r', StringComparison.Ordinal) || !text.EndsWith('\n'))
			return (null, $"the suggested edit was dropped: {file} has Windows line endings or no final newline, which the patch does not cover.");
		var first = text.IndexOf(old, StringComparison.Ordinal);
		if (first < 0)
			return (null, $"the suggested edit was dropped: its old text is not in {file}.");
		if (text.IndexOf(old, first + 1, StringComparison.Ordinal) >= 0)
			return (null, $"the suggested edit was dropped: its old text occurs more than once in {file}.");
		var end = first + old.Length;

		// Deleting whole lines deletes their line breaks too, or an empty line would be left behind.
		if (replacement.Length == 0 && (first == 0 || text[first - 1] == '\n') && end < text.Length && text[end] == '\n')
		{
			old += "\n";
			end++;
		}

		if (taken.Any(t => t.File == file && first < t.End && t.Start < end))
			return (null, "the suggested edit was dropped: it overlaps another edit to the same text.");
		taken.Add((file, first, end));
		return (new SuggestedEdit(file, old, replacement), null);
	}

	/// <summary>A unified diff of one file with every edit applied, or null when there is nothing to change.</summary>
	private static string? FileDiff(string path, string text, List<SuggestedEdit> edits)
	{
		var located = edits
			.Select(e => (Edit: e, Start: text.IndexOf(e.Old, StringComparison.Ordinal)))
			.Where(x => x.Start >= 0)
			.OrderBy(x => x.Start)
			.ToList();
		if (located.Count == 0)
			return null;
		var newText = new StringBuilder();
		var cursor = 0;
		foreach (var (edit, start) in located)
		{
			newText.Append(text, cursor, start - cursor).Append(edit.New);
			cursor = start + edit.Old.Length;
		}

		newText.Append(text, cursor, text.Length - cursor);
		var oldLines = text[..^1].Split('\n');
		var newLines = newText.ToString()[..^1].Split('\n');

		// Where the two versions differ: trim what they share at both ends of each edited region, one region per edit group.
		var lineStarts = new List<int> { 0 };
		for (var i = 0; i < text.Length; i++)
			if (text[i] == '\n')
				lineStarts.Add(i + 1);

		int LineOf(int offset)
		{
			var at = lineStarts.BinarySearch(offset);
			return at >= 0 ? at : ~at - 1;
		}

		List<(int OldFrom, int OldTo, int Shift)> regions = [];
		var shift = 0;
		foreach (var (edit, start) in located)
		{
			var from = LineOf(start);
			var to = LineOf(start + edit.Old.Length - 1);
			var delta = edit.New.Count(c => c == '\n') - edit.Old.Count(c => c == '\n');
			if (regions.Count > 0 && from <= regions[^1].OldTo + (2 * Context))
				regions[^1] = (regions[^1].OldFrom, Math.Max(regions[^1].OldTo, to), shift + delta);
			else
				regions.Add((from, to, shift + delta));
			shift += delta;
		}

		var sb = new StringBuilder();
		sb.Append("--- a/").Append(path).Append('\n').Append("+++ b/").Append(path).Append('\n');
		var before = 0;
		foreach (var (oldFrom, oldTo, shiftAfter) in regions)
		{
			var ctxFrom = Math.Max(0, oldFrom - Context);
			var ctxTo = Math.Min(oldLines.Length - 1, oldTo + Context);
			var newFrom = ctxFrom + before;
			var newTo = ctxTo + shiftAfter;
			sb.Append(CultureInfo.InvariantCulture, $"@@ -{ctxFrom + 1},{ctxTo - ctxFrom + 1} +{newFrom + 1},{newTo - newFrom + 1} @@\n");
			for (var i = ctxFrom; i < oldFrom; i++)
				sb.Append(' ').Append(oldLines[i]).Append('\n');
			for (var i = oldFrom; i <= oldTo; i++)
				sb.Append('-').Append(oldLines[i]).Append('\n');
			for (var i = oldFrom + before; i <= oldTo + shiftAfter; i++)
				sb.Append('+').Append(newLines[i]).Append('\n');
			for (var i = oldTo + 1; i <= ctxTo; i++)
				sb.Append(' ').Append(oldLines[i]).Append('\n');
			before = shiftAfter;
		}

		return sb.ToString();
	}

	private static string Join(string? note, string why) => note is null ? why : note + " " + why;
}
