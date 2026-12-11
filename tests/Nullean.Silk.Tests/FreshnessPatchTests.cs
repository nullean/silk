using System.Diagnostics;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Freshness;

namespace Nullean.Silk.Tests;

public class FreshnessPatchTests
{
	private sealed class Skill : IDisposable
	{
		public Skill(string skillMd, string? api = null)
		{
			Dir = Directory.CreateTempSubdirectory("silk-patch-");
			File.WriteAllText(Path.Combine(Dir.FullName, "SKILL.md"), skillMd);
			if (api is not null)
			{
				Directory.CreateDirectory(Path.Combine(Dir.FullName, "references"));
				File.WriteAllText(Path.Combine(Dir.FullName, "references", "api.md"), api);
			}
		}

		public DirectoryInfo Dir { get; }

		public string Path_ => Dir.FullName;

		// git on Windows may check the patched file out with CRLF line endings; the content is what is compared.
		public string Read(string file = "SKILL.md") => File.ReadAllText(Path.Combine(Dir.FullName, file)).Replace("\r\n", "\n", StringComparison.Ordinal);

		public void Dispose() => Dir.Delete(true);
	}

	private static string Numbered(int count, Func<int, string>? line = null) =>
		string.Concat(Enumerable.Range(1, count).Select(i => (line?.Invoke(i) ?? "line " + i) + "\n"));

	private static FreshnessFinding Stale(string claim, SuggestedEdit? edit, FreshnessVerdict verdict = FreshnessVerdict.Stale, string? accepted = null) =>
		new(claim, "SKILL.md", null, verdict, "the docs say otherwise here", "why", null, accepted, edit);

	private static (string Patch, int Edits, int Files) Build(Skill skill, params FreshnessFinding[] findings) =>
		FreshnessPatch.Build(
			[new SkillFreshness("s", 1, FreshnessPatch.VerifyEdits(skill.Path_, findings), skill.Path_)],
			p => "skills/s/" + Path.GetRelativePath(skill.Path_, p).Replace('\\', '/')
		);

	/// <summary>Applies a patch with git, which is the consumer that matters; null when git is not installed.</summary>
	private static (int Exit, string Output)? GitApply(string directory, string patch)
	{
		File.WriteAllText(Path.Combine(directory, "the.patch"), patch);
		try
		{
			var start = new ProcessStartInfo("git", ["apply", "-p3", "--verbose", "the.patch"])
			{
				WorkingDirectory = directory,
				RedirectStandardError = true,
				RedirectStandardOutput = true
			};
			using var process = Process.Start(start)!;
			var text = process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd();
			process.WaitForExit();
			return (process.ExitCode, text);
		}
		catch (System.ComponentModel.Win32Exception)
		{
			return null;
		}
	}

	[Test]
	public void The_agents_suggested_edit_is_read_from_the_finding_and_ignored_when_incomplete()
	{
		static FreshnessFinding Read(JsonNode? edit)
		{
			var finding = new JsonObject { ["claim"] = "c", ["verdict"] = "unverifiable", ["suggested_edit"] = edit };
			return FreshnessCheck.Evaluate(
				"```json\n" + new JsonObject { ["findings"] = new JsonArray(finding) }.ToJsonString() + "\n```",
				[],
				"elastic-docs"
			)[0];
		}

		Read(new JsonObject { ["file"] = "SKILL.md", ["old"] = "a b", ["new"] = "c d\n" }).Edit.Should().Be(new SuggestedEdit("SKILL.md", "a b", "c d"));
		Read(new JsonObject { ["file"] = "SKILL.md", ["old"] = "a" }).Edit.Should().BeNull();
		Read(JsonValue.Create("rewrite it")).Edit.Should().BeNull();
		Read(null).Edit.Should().BeNull();
		Read(new JsonObject { ["file"] = "SKILL.md", ["old"] = "a", ["new"] = "" }).Edit.Should().Be(new SuggestedEdit("SKILL.md", "a", ""));
	}

	[Test]
	public void A_valid_edit_on_a_stale_claim_is_kept_and_everything_else_is_dropped_with_the_reason()
	{
		using var skill = new Skill(Numbered(6) + "The limit is 100.\n", "intro\nGET /x\n");

		SuggestedEdit Edit(string file = "SKILL.md", string old = "The limit is 100.", string @new = "The limit is 50.") => new(file, old, @new);

		var checkedFindings = FreshnessPatch.VerifyEdits(
			skill.Path_,
			[
				Stale("ok", Edit()),
				Stale("not stale", Edit("references/api.md", "GET /x", "GET /y"), FreshnessVerdict.Unverifiable),
				Stale("outside", Edit("../x.md")),
				Stale("not markdown", Edit("run.sh")),
				Stale("absolute", Edit("/etc/passwd.md")),
				Stale("missing file", Edit("references/none.md")),
				Stale("not there", Edit(old: "nothing like this")),
				Stale("twice", Edit(old: "line")),
				Stale("no change", Edit(@new: "The limit is 100.")),
				Stale("empty old", Edit(old: "\n")),
				Stale("too long", Edit(@new: new string('x', FreshnessPatch.MaxEditCharacters + 1))),
				Stale("overlap", Edit(old: "limit is 100", @new: "limit is 7")),
			]
		);

		checkedFindings[0].Edit.Should().NotBeNull();
		checkedFindings[0].Note.Should().BeNull();
		var notes = checkedFindings.Skip(1).Select(f => f.Note ?? "").ToList();
		notes.Should().OnlyContain(n => n.Contains("suggested edit"));
		notes[0].Should().Contain("not verified stale");
		notes[1].Should().Contain("inside the skill");
		notes[2].Should().Contain("Markdown file");
		notes[3].Should().Contain("Markdown file");
		notes[4].Should().Contain("does not exist");
		notes[5].Should().Contain("not in SKILL.md");
		notes[6].Should().Contain("more than once");
		notes[7].Should().Contain("changes nothing");
		notes[8].Should().Contain("1 to");
		notes[9].Should().Contain("at most");
		notes[10].Should().Contain("overlaps");
		checkedFindings.Skip(1).Should().OnlyContain(f => f.Edit == null);
	}

	[Test]
	public void A_file_with_windows_line_endings_or_no_final_newline_is_not_patched()
	{
		using var crlf = new Skill("a\r\nb 1\r\n");
		using var bare = new Skill("a\nb 1");

		FreshnessPatch.VerifyEdits(crlf.Path_, [Stale("c", new SuggestedEdit("SKILL.md", "b 1", "b 2"))])[0].Note.Should().Contain("Windows line endings");
		FreshnessPatch.VerifyEdits(bare.Path_, [Stale("c", new SuggestedEdit("SKILL.md", "b 1", "b 2"))])[0].Note.Should().Contain("no final newline");
	}

	[Test]
	public void One_edit_is_a_unified_diff_with_three_lines_of_context_that_git_applies()
	{
		using var skill = new Skill(Numbered(9, i => i == 5 ? "The limit is 100." : "line " + i));

		var (patch, edits, files) = Build(skill, Stale("c", new SuggestedEdit("SKILL.md", "The limit is 100.", "The limit is 50.")));

		(edits, files).Should().Be((1, 1));
		patch.Should().Be(
			"--- a/skills/s/SKILL.md\n+++ b/skills/s/SKILL.md\n@@ -2,7 +2,7 @@\n line 2\n line 3\n line 4\n-The limit is 100.\n+The limit is 50.\n line 6\n line 7\n line 8\n"
		);
		skill.Read().Should().Contain("The limit is 100.", "silk never edits the skill itself");
		if (GitApply(skill.Path_, patch) is { } git)
		{
			git.Exit.Should().Be(0, git.Output);
			skill.Read().Should().Be(Numbered(9, i => i == 5 ? "The limit is 50." : "line " + i));
		}
	}

	[Test]
	public void An_edit_can_grow_shrink_or_delete_lines_and_two_edits_far_apart_are_two_hunks_with_shifted_offsets()
	{
		var original = Numbered(
			30,
			i =>
				i switch
				{
					4 => "alpha",
					5 => "beta",
					25 => "omega",
					_ => "line " + i
				}
		);
		using var skill = new Skill(original);

		var (patch, edits, _) = Build(
			skill,
			Stale("a", new SuggestedEdit("SKILL.md", "alpha\nbeta", "one\ntwo\nthree")),
			Stale("b", new SuggestedEdit("SKILL.md", "omega\n", ""))
		);

		edits.Should().Be(2);
		patch.Split('\n').Count(l => l.StartsWith("@@", StringComparison.Ordinal)).Should().Be(2);
		patch.Should().Contain("@@ -1,8 +1,9 @@").And.Contain("@@ -22,7 +23,6 @@");
		if (GitApply(skill.Path_, patch) is { } git)
		{
			git.Exit.Should().Be(0, git.Output);
			skill
				.Read()
				.Should()
				.Be(
					Numbered(
						30,
						i =>
							i switch
							{
								4 => "one\ntwo\nthree",
								5 => "\u0000",
								25 => "\u0000",
								_ => "line " + i
							}
					).Replace("\u0000\n", "")
				);
		}
	}

	[Test]
	public void Edits_close_together_share_a_hunk_and_edits_in_several_files_each_get_a_diff()
	{
		using var skill = new Skill(Numbered(12, i => i is 4 or 8 ? "old " + i : "line " + i), "intro\nGET /x\n");

		var (patch, edits, files) = Build(
			skill,
			Stale("a", new SuggestedEdit("SKILL.md", "old 4", "new 4")),
			Stale("b", new SuggestedEdit("SKILL.md", "old 8", "new 8")),
			Stale("c", new SuggestedEdit("references/api.md", "GET /x", "GET /y"))
		);

		(edits, files).Should().Be((3, 2));
		patch.Split('\n').Count(l => l.StartsWith("@@", StringComparison.Ordinal)).Should().Be(2);
		patch.Should().Contain("--- a/skills/s/references/api.md");
		if (GitApply(skill.Path_, patch) is { } git)
		{
			git.Exit.Should().Be(0, git.Output);
			skill
				.Read()
				.Should()
				.Be(
					Numbered(
						12,
						i =>
							i switch
							{
								4 => "new 4",
								8 => "new 8",
								_ => "line " + i
							}
					)
				);
			skill.Read("references/api.md").Should().Be("intro\nGET /y\n");
		}
	}

	[Test]
	public void An_edit_at_the_very_start_or_end_of_a_file_still_applies()
	{
		using var skill = new Skill("first\nmiddle\nlast\n");

		var (patch, _, _) = Build(
			skill,
			Stale("a", new SuggestedEdit("SKILL.md", "first", "FIRST")),
			Stale("b", new SuggestedEdit("SKILL.md", "last", "LAST\nextra"))
		);

		if (GitApply(skill.Path_, patch) is { } git)
		{
			git.Exit.Should().Be(0, git.Output);
			skill.Read().Should().Be("FIRST\nmiddle\nLAST\nextra\n");
		}
	}

	[Test]
	public void Only_edits_on_stale_claims_that_are_not_accepted_reach_the_patch_and_nothing_is_an_empty_patch()
	{
		using var skill = new Skill("a 1\nb 1\nc 1\n");

		var (patch, edits, _) = Build(
			skill,
			Stale("kept", new SuggestedEdit("SKILL.md", "a 1", "a 2")),
			Stale("accepted", new SuggestedEdit("SKILL.md", "b 1", "b 2"), accepted: "known"),
			Stale("unverified", new SuggestedEdit("SKILL.md", "c 1", "c 2"), FreshnessVerdict.Unverifiable)
		);

		edits.Should().Be(1);
		patch.Should().Contain("+a 2").And.NotContain("b 2").And.NotContain("c 2");
		Build(skill, Stale("none", null)).Should().Be(("", 0, 0));
	}

	[Test]
	public void The_report_and_json_show_the_suggested_edit()
	{
		var finding = Stale("c", new SuggestedEdit("SKILL.md", "old text", "new text"));

		FreshnessCheck.Render("s", [finding]).Should().Contain("suggested edit to SKILL.md: `old text` -> `new text`");
		var edit = FreshnessCheck.ToJson("s", [finding])["findings"]![0]!["suggested_edit"]!;
		(edit["file"]!.GetValue<string>(), edit["old"]!.GetValue<string>(), edit["new"]!.GetValue<string>()).Should().Be(("SKILL.md", "old text", "new text"));
		FreshnessCheck.ToJson("s", [Stale("c", null)])["findings"]![0]!["suggested_edit"].Should().BeNull();
		FreshnessCheck.BuildPrompt("s", "skill/s").Should().Contain("suggested_edit").And.Contain("copied");
		(JsonNode.Parse("{}") is JsonObject).Should().BeTrue();
	}
}
