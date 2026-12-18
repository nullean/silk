using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Model;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class BundleLoaderTests
{
	private static Suite Load(string head) =>
		SuiteLoader.Parse(
			"""
			name: b
			scenarios:
			  - id: s
			    prompt: p
			    success_criteria: c
			""" + "\n" +
				head
		);

	private static string Message(string head) => ((Action)(() => Load(head))).Should().Throw<FormatException>().Which.Message;

	[Test]
	public void A_bundle_makes_an_alone_arm_and_an_arm_per_size_taking_the_pool_in_order()
	{
		var suite = Load("skills: [s/esql]\nbundle:\n  pool: [s/a, s/b, s/c, s/d]\n  sizes: [3, 5]");

		suite.Arms!.Keys.Should().Equal("alone", "bundle-3", "bundle-5");
		suite.Arms["alone"].Skills.Should().Equal("s/esql");
		suite.Arms["bundle-3"].Skills.Should().Equal("s/esql", "s/a", "s/b");
		suite.Arms["bundle-5"].Skills.Should().Equal("s/esql", "s/a", "s/b", "s/c", "s/d");
	}

	[Test]
	public void A_bundle_with_arms_is_an_error() =>
		Message("skills: [s/x]\narms:\n  a: {skills: [s/x]}\nbundle:\n  pool: [s/a]\n  sizes: [2]").Should().Contain("either arms or a bundle");

	[Test]
	public void A_bundle_needs_a_skill_under_test() => Message("bundle:\n  pool: [s/a]\n  sizes: [2]").Should().Contain("skill under test");

	[Test]
	public void A_bundle_needs_a_pool_and_sizes()
	{
		Message("skills: [s/x]\nbundle:\n  sizes: [2]").Should().Contain("pool");
		Message("skills: [s/x]\nbundle:\n  pool: [s/a]").Should().Contain("sizes");
	}

	[Test]
	public void A_size_must_exceed_the_skills_under_test_and_fit_the_pool()
	{
		Message("skills: [s/x]\nbundle:\n  pool: [s/a]\n  sizes: [1]").Should().Contain("not larger");
		Message("skills: [s/x]\nbundle:\n  pool: [s/a]\n  sizes: [3]").Should().Contain("needs 2 other skills").And.Contain("pool has 1");
		Load("skills: [s/x]\nbundle:\n  pool: [s/a]\n  sizes: [2]").Arms!["bundle-2"].Skills.Should().Equal("s/x", "s/a");
	}

	[Test]
	public void Sizes_are_whole_numbers_and_not_repeated()
	{
		Message("skills: [s/x]\nbundle:\n  pool: [s/a, s/b]\n  sizes: [two]").Should().Contain("whole numbers");
		Message("skills: [s/x]\nbundle:\n  pool: [s/a, s/b]\n  sizes: [-2]").Should().Contain("whole numbers");
		Message("skills: [s/x]\nbundle:\n  pool: [s/a, s/b]\n  sizes: [0]").Should().Contain("whole numbers");
		Message("skills: [s/x]\nbundle:\n  pool: [s/a, s/b]\n  sizes: [2, 2]").Should().Contain("twice");
	}

	[Test]
	public void The_pool_cannot_repeat_a_skill_or_hold_the_one_under_test()
	{
		Message("skills: [s/x]\nbundle:\n  pool: [t/x]\n  sizes: [2]").Should().Contain("already a skill under test");
		Message("skills: [s/x]\nbundle:\n  pool: [s/a, t/a]\n  sizes: [3]").Should().Contain("'a' twice");
	}

	[Test]
	public void An_unknown_bundle_key_is_named() => Message("skills: [s/x]\nbundle:\n  pool: [s/a]\n  sizes: [2]\n  size: 3").Should().Contain("no key 'size'");
}

public class SkillFootprintTests
{
	[Test]
	public void The_header_reads_a_plain_a_quoted_and_a_folded_description()
	{
		SkillFootprint.ReadHeader("---\nname: a\ndescription: Does a thing.\n---\nbody").Should().Be(("a", "Does a thing."));
		SkillFootprint.ReadHeader("---\nname: \"b\"\ndescription: 'Quoted: yes'\n---\n").Should().Be(("b", "Quoted: yes"));
		SkillFootprint.ReadHeader("---\nname: c\ndescription: >\n  First line\n  second line\nother: x\n---\n").Should().Be(("c", "First line second line"));
		SkillFootprint.ReadHeader("---\nname: d\ndescription: |-\n  One\n  Two\n---\n").Should().Be(("d", "One Two"));
	}

	[Test]
	public void A_file_without_frontmatter_has_an_empty_header()
	{
		SkillFootprint.ReadHeader("# Just a heading\n---\nname: x\n").Should().Be(("", ""));
		SkillFootprint.ReadHeader("intro\nname: x\ndescription: y\n").Should().Be(("", ""));
	}

	[Test]
	public void The_header_stops_at_the_closing_fence() =>
		SkillFootprint.ReadHeader("---\nname: a\ndescription: d\n---\nname: body\ndescription: body text\n").Should().Be(("a", "d"));

	[Test]
	public void The_estimate_is_four_characters_a_token_over_every_skill_and_ignores_a_missing_file()
	{
		using var dir = new TempDir();
		var a = Path.Combine(dir.Path, "a");
		var b = Path.Combine(dir.Path, "b");
		Directory.CreateDirectory(a);
		Directory.CreateDirectory(b);
		File.WriteAllText(Path.Combine(a, "SKILL.md"), "---\nname: aa\ndescription: " + new string('x', 38) + "\n---\n"); // 2 + 38 + 2 = 42
		File.WriteAllText(Path.Combine(b, "SKILL.md"), "---\nname: bb\ndescription: " + new string('y', 38) + "\n---\n"); // 42

		SkillFootprint.EstimateTokens([a]).Should().Be(11);
		SkillFootprint.EstimateTokens([a, b]).Should().Be(21);
		SkillFootprint.EstimateTokens([a, Path.Combine(dir.Path, "missing")]).Should().Be(11);
	}
}

public class BundleSweepCommandTests
{
	private const string Yaml =
		"""
		name: sweep
		skills: [skills/esql]
		bundle:
		  pool: [skills/ingest, skills/security]
		  sizes: [2, 3]
		scenarios:
		  - id: asks-esql
		    prompt: p
		    triggers: esql
		    success_criteria: c
		  - id: unrelated
		    prompt: q
		    triggers: none
		    success_criteria: c
		""";

	[Test]
	public async Task A_sweep_reports_each_bundle_and_a_table_by_bundle_and_fails_when_a_bundle_drowns_the_skill()
	{
		using var dir = new TempDir();
		foreach (var name in new[] { "esql", "ingest", "security" })
		{
			var skill = Path.Combine(dir.Path, "skills", name);
			Directory.CreateDirectory(skill);
			File.WriteAllText(Path.Combine(skill, "SKILL.md"), $"---\nname: {name}\ndescription: {new string('d', 38 - name.Length)}\n---\n");
		}

		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(suite, Yaml);
		var output = new StringWriter();
		var cli = new SilkCli(
			output,
			new StringWriter(),
			dir.Path,
			_ => null,
			name => name == "fake"
				? new FakeAgent(
					// the skill loads on its own and among one other, and is drowned by the third: the agent loads another skill instead
					spec =>
					{
						var present = Directory.GetDirectories(Path.Combine(spec.WorkingDirectory, ".fake", "skills")).Length;
						if (spec.Prompt != "p")
							return Samples.Run([]);
						return Samples.Run([
							new ToolCall("i", null, "Skill", JsonNode.Parse(present >= 3 ? """{"skill":"ingest"}""" : """{"skill":"esql"}"""), null, false)
						]);
					},
					".fake/skills"
				)
				: null,
			_ => new FakeJudge(true)
		);
		var run = Path.Combine(dir.Path, "run");
		await cli.RunAsync(suite, "fake", null, run, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		var code = cli.Triggers(suite, run);

		var text = output.ToString();
		text.Should().Contain("##### alone (1 skill) #####").And.Contain("##### bundle-2 (2 skills) #####").And.Contain("##### bundle-3 (3 skills) #####");
		text.Should().Contain("by bundle:");
		var table = text[text.IndexOf("by bundle:", StringComparison.Ordinal)..]
			.ReplaceLineEndings("\n")
			.Split('\n')
			.Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
			.ToList();
		table.Should().Contain("alone 1 100% (1/1) 0% (0/1) about 10 tokens");
		table.Should().Contain("bundle-2 2 100% (1/1) 0% (0/1) about 20 tokens");
		table.Should().Contain("bundle-3 3 0% (0/1) 0% (0/1) about 30 tokens");
		text.Should().Contain("loaded for 0/1 (0%) of its prompts; taken by ingest (1)");
		code.Should().Be(1);
	}
}
