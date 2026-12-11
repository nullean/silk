using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Freshness;

namespace Nullean.Silk.Tests;

public class FreshnessReportsTests
{
	private static FreshnessFinding Stale(
		string claim,
		string location = "SKILL.md",
		string? accepted = null,
		FreshnessVerdict verdict = FreshnessVerdict.Stale
	) => new(claim, location, "https://docs/x", verdict, "the docs say otherwise", "renamed", null, accepted);

	private sealed class Skill : IDisposable
	{
		public Skill()
		{
			Root = Directory.CreateTempSubdirectory("silk-sarif-");
			Dir = Directory.CreateDirectory(Path.Combine(Root.FullName, "skill"));
			File.WriteAllText(Path.Combine(Root.FullName, "outside.md"), "`elastic es count` is here\n");
			File.WriteAllText(
				Path.Combine(Dir.FullName, "SKILL.md"),
				"# s\n\nUse the API.\n\n1. Call POST /api/cases to create.\n2. Run `elastic es count` next.\n"
			);
			Directory.CreateDirectory(Path.Combine(Dir.FullName, "references"));
			File.WriteAllText(Path.Combine(Dir.FullName, "references", "api.md"), "intro\n\n| GET kbn:/api/cases/_find | `perPage` |\n");
		}

		public DirectoryInfo Root { get; }

		public DirectoryInfo Dir { get; }

		public string Path_ => Dir.FullName;

		public void Dispose() => Root.Delete(true);
	}

	[Test]
	public void A_finding_points_at_the_file_its_location_names_and_the_line_holding_what_the_claim_quotes()
	{
		using var skill = new Skill();

		FreshnessReports.Locate(skill.Path_, Stale("uses `elastic es count`")).Should().Be(new FreshnessReports.Spot("SKILL.md", 6));
		FreshnessReports.Locate(skill.Path_, Stale("POST /api/cases creates a case")).Should().Be(new FreshnessReports.Spot("SKILL.md", 5));
		FreshnessReports
			.Locate(skill.Path_, Stale("GET kbn:/api/cases/_find searches", "SKILL.md step 2; references/api.md Search"))
			.Should()
			.Be(new FreshnessReports.Spot("references/api.md", 3));
		FreshnessReports
			.Locate(skill.Path_, Stale("the `PERPAGE` default", "(references/api.md)"))
			.Should()
			.Be(new FreshnessReports.Spot("references/api.md", 3));
	}

	[Test]
	public void A_finding_it_cannot_place_is_on_line_one_of_the_skill_file_and_never_outside_the_skill()
	{
		using var skill = new Skill();

		FreshnessReports.Locate(skill.Path_, Stale("nothing quoted here")).Should().Be(new FreshnessReports.Spot("SKILL.md", 1));
		FreshnessReports.Locate(skill.Path_, Stale("uses `not in the file`")).Should().Be(new FreshnessReports.Spot("SKILL.md", 1));
		FreshnessReports.Locate(skill.Path_, Stale("nothing quoted", "SKILL.md; references/api.md")).Should().Be(new FreshnessReports.Spot("SKILL.md", 1));
		FreshnessReports
			.Locate(skill.Path_, Stale("nothing quoted", "references/api.md; SKILL.md"))
			.Should()
			.Be(new FreshnessReports.Spot("references/api.md", 1));
		FreshnessReports.Locate(skill.Path_, Stale("x", "references/missing.md")).Should().Be(new FreshnessReports.Spot("SKILL.md", 1));
		FreshnessReports.Locate(skill.Path_, Stale("`elastic es count`", "references/../../outside.md")).File.Should().Be("SKILL.md");
	}

	private static JsonObject Sarif(IReadOnlyList<SkillFreshness> skills, bool unverifiable = false) =>
		FreshnessReports.Sarif(skills, p => "repo/" + Path.GetFileName(p), unverifiable, "9.9");

	[Test]
	public void Stale_claims_become_error_results_at_their_file_and_line_with_the_evidence()
	{
		using var skill = new Skill();
		var log = Sarif([
			new SkillFreshness(
				"cases",
				1,
				[Stale("uses `elastic es count`"), new FreshnessFinding("ok", "SKILL.md", null, FreshnessVerdict.Current, "agree here ok", "", null)],
				skill.Path_
			)
		]);

		log["version"]!.GetValue<string>().Should().Be("2.1.0");
		var run = log["runs"]![0]!;
		run["tool"]!["driver"]!["version"]!.GetValue<string>().Should().Be("9.9");
		var result = run["results"]!.AsArray().Single()!;
		result["ruleId"]!.GetValue<string>().Should().Be("silk.freshness.stale");
		result["level"]!.GetValue<string>().Should().Be("error");
		result["message"]!["text"]!
			.GetValue<string>()
			.Should()
			.Contain("cases: uses `elastic es count`")
			.And
			.Contain("the docs say otherwise")
			.And
			.Contain("https://docs/x");
		var location = result["locations"]![0]!["physicalLocation"]!;
		location["artifactLocation"]!["uri"]!.GetValue<string>().Should().Be("repo/SKILL.md");
		location["region"]!["startLine"]!.GetValue<int>().Should().Be(6);
		result["suppressions"].Should().BeNull();
		run["invocations"]![0]!["executionSuccessful"]!.GetValue<bool>().Should().BeTrue();
	}

	[Test]
	public void An_accepted_claim_is_suppressed_with_its_reason_and_unverifiable_ones_appear_only_when_asked()
	{
		using var skill = new Skill();
		SkillFreshness[] skills =
		[
			new("cases", 0, [Stale("a `elastic es count`", accepted: "an alias"), Stale("b", verdict: FreshnessVerdict.Unverifiable)], skill.Path_)
		];

		var results = Sarif(skills)["runs"]![0]!["results"]!.AsArray();
		results.Should().HaveCount(1);
		results[0]!["suppressions"]![0]!["justification"]!.GetValue<string>().Should().Be("an alias");
		results[0]!["suppressions"]![0]!["kind"]!.GetValue<string>().Should().Be("external");

		var all = Sarif(skills, unverifiable: true)["runs"]![0]!["results"]!.AsArray();
		all.Should().HaveCount(2);
		all[1]!["ruleId"]!.GetValue<string>().Should().Be("silk.freshness.unverifiable");
		all[1]!["level"]!.GetValue<string>().Should().Be("note");
	}

	[Test]
	public void A_skill_that_could_not_be_checked_is_a_notification_and_the_invocation_failed()
	{
		var run = Sarif([new SkillFreshness("broken", 3, null)])["runs"]![0]!;

		run["results"]!.AsArray().Should().BeEmpty();
		run["invocations"]![0]!["executionSuccessful"]!.GetValue<bool>().Should().BeFalse();
		run["invocations"]![0]!["toolExecutionNotifications"]![0]!["message"]!["text"]!
			.GetValue<string>()
			.Should()
			.Contain("broken")
			.And
			.Contain("exit code 3");
	}

	[Test]
	public void The_fingerprint_follows_the_skill_and_the_claim_wording_not_case_or_spacing()
	{
		string Print(string skill, string claim) =>
			Sarif([new SkillFreshness(skill, 1, [Stale(claim)])])["runs"]![0]!["results"]![0]!["partialFingerprints"]!["silkClaim/v1"]!.GetValue<string>();

		Print("a", "The  limit is 100").Should().Be(Print("a", "the limit IS 100"));
		Print("a", "The limit is 100").Should().NotBe(Print("b", "The limit is 100")).And.NotBe(Print("a", "The limit is 50"));
	}

	[Test]
	public void Annotations_are_errors_for_stale_claims_that_are_not_accepted_and_for_skills_that_could_not_run()
	{
		using var skill = new Skill();
		var commands = FreshnessReports.Annotations(
			[
				new SkillFreshness(
					"cases",
					1,
					[Stale("uses `elastic es count`"), Stale("x", accepted: "known"), Stale("y", verdict: FreshnessVerdict.Unverifiable)],
					skill.Path_
				),
				new SkillFreshness("broken", 3, null),
			],
			p => "skills/" + Path.GetFileName(p)
		);

		commands.Should().HaveCount(2);
		commands[0]
			.Should()
			.StartWith("::error file=skills/SKILL.md,line=6,title=silk freshness%3A cases is stale::")
			.And
			.Contain("cases: uses `elastic es count`");
		commands[1].Should().StartWith("::error title=silk freshness broken::");
	}

	[Test]
	public void Annotation_text_is_escaped_and_a_file_outside_the_workspace_is_left_out()
	{
		using var skill = new Skill();
		var commands = FreshnessReports.Annotations([new SkillFreshness("s", 1, [Stale("50% of `a,b`\nline")], skill.Path_)], _ => null);

		commands.Single().Should().NotContain("file=").And.Contain("50%25 of").And.NotContain("\n");
	}
}
