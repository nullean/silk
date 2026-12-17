using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Model;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class TriggerTakersTests
{
	private static string[] Lines(TriggerTakers t) => t.Lines().ToArray();

	[Test]
	public void A_prompt_another_skill_took_is_counted_against_the_owner_and_the_taker()
	{
		var t = new TriggerTakers(["esql", "ingest"]);
		t.Add("esql", ["ingest"]);

		var lines = Lines(t);
		lines[0].Should().Be("esql    loaded for 0/1 (0%) of its prompts; taken by ingest (1)");
		lines[1].Should().Be("ingest  loaded for 0/0 of its prompts; loaded for 1 prompt(s) meant for others");
	}

	[Test]
	public void A_prompt_nobody_took_is_reported_as_no_skill_loaded()
	{
		var t = new TriggerTakers(["a", "b"]);
		t.Add("a", []);

		Lines(t)[0].Should().Be("a  loaded for 0/1 (0%) of its prompts; no skill loaded (1)");
		Lines(t)[1].Should().Be("b  loaded for 0/0 of its prompts");
	}

	[Test]
	public void A_hit_counts_for_the_owner_and_loading_an_extra_skill_counts_as_straying()
	{
		var t = new TriggerTakers(["a", "b"]);
		t.Add("a", ["a", "b"]);

		var lines = Lines(t);
		lines[0].Should().Be("a  loaded for 1/1 (100%) of its prompts");
		lines[1].Should().Be("b  loaded for 0/0 of its prompts; loaded for 1 prompt(s) meant for others");
	}

	[Test]
	public void A_none_prompt_counts_every_skill_that_loaded_as_straying_and_is_nobodys_expected()
	{
		var t = new TriggerTakers(["a", "b"]);
		t.Add("none", ["b"]);
		t.Add("none", []);

		var lines = Lines(t);
		lines[0].Should().Be("a  loaded for 0/0 of its prompts");
		lines[1].Should().Be("b  loaded for 0/0 of its prompts; loaded for 1 prompt(s) meant for others");
	}

	[Test]
	public void Takers_are_listed_in_name_order_with_counts()
	{
		var t = new TriggerTakers(["a", "b", "c"]);
		t.Add("a", ["c"]);
		t.Add("a", ["b"]);
		t.Add("a", ["c"]);

		Lines(t)[0].Should().Be("a  loaded for 0/3 (0%) of its prompts; taken by b (1), taken by c (2)");
	}

	[Test]
	public void The_question_is_only_asked_of_a_suite_with_several_skills() =>
		(new TriggerTakers(["a"]).HasSeveralSkills, new TriggerTakers(["a", "b"]).HasSeveralSkills).Should().Be((false, true));
}

public class TriggerTakersCommandTests
{
	private const string Yaml =
		"""
		name: bundle
		skills: [skills/esql, skills/ingest]
		scenarios:
		  - id: asks-esql
		    prompt: take-by-ingest
		    triggers: esql
		    success_criteria: c
		  - id: asks-ingest
		    prompt: take-by-ingest
		    triggers: ingest
		    success_criteria: c
		  - id: unrelated
		    prompt: take-by-none
		    triggers: none
		    success_criteria: c
		""";

	[Test]
	public async Task Triggers_says_which_skill_took_each_prompt_in_a_bundle()
	{
		using var dir = new TempDir();
		foreach (var name in new[] { "esql", "ingest" })
		{
			var skill = Path.Combine(dir.Path, "skills", name);
			Directory.CreateDirectory(skill);
			File.WriteAllText(Path.Combine(skill, "SKILL.md"), $"---\nname: {name}\n---\n");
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
					// every prompt but the last is taken by the ingest skill
					spec => spec.Prompt == "take-by-ingest"
						? Samples.Run([new ToolCall("i", null, "Skill", System.Text.Json.Nodes.JsonNode.Parse("""{"skill":"ingest"}"""), null, false)])
						: Samples.Run([]),
					".fake/skills"
				)
				: null,
			_ => new FakeJudge(true)
		);
		var run = Path.Combine(dir.Path, "run");
		await cli.RunAsync(suite, "fake", null, run, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		var code = cli.Triggers(suite, run);

		var text = output.ToString();
		text.Should().Contain("who took each prompt:");
		text.Should().Contain("esql    loaded for 0/1 (0%) of its prompts; taken by ingest (1)");
		text.Should().Contain("ingest  loaded for 1/1 (100%) of its prompts; loaded for 1 prompt(s) meant for others");
		code.Should().Be(1);
	}
}
