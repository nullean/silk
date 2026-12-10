using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Drafting;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;

namespace Nullean.Silk.Tests;

public class DraftTests
{
	private const string Reply =
		"""
		{"tasks":[
		  {"id":"List Cases!","prompt":"Show me the open cases","rubric":["Uses the find endpoint","Filters on status open"]},
		  {"id":"create-case","prompt":"Open a case titled \"disk full\"","rubric":["Sends a title"]}],
		 "negatives":[{"id":"logs-question","prompt":"How do I tail a log file?","why":"it is about the shell"}]}
		""";

	[Test]
	public void The_reply_is_read_with_ids_cleaned_and_fences_removed()
	{
		var draft = SkillDraft.Parse("```json\n" + Reply + "\n```");

		draft.Tasks.Select(t => t.Id).Should().Equal("list-cases", "create-case");
		draft.Tasks[0].Rubric.Should().Equal("Uses the find endpoint", "Filters on status open");
		draft.Negatives.Should().ContainSingle().Which.Should().Be(new DraftedNegative("logs-question", "How do I tail a log file?", "it is about the shell"));
	}

	[Test]
	[Arguments("not json", "valid JSON")]
	[Arguments("[]", "not a JSON object")]
	[Arguments("""{"tasks":[]}""", "no tasks")]
	[Arguments("""{"tasks":[{"id":"a","prompt":"p","rubric":[]}]}""", "no rubric")]
	[Arguments("""{"tasks":[{"id":"a","rubric":["x"]}]}""", "no prompt")]
	[Arguments("""{"tasks":[{"prompt":"p","rubric":["x"]}]}""", "no id")]
	[Arguments("""{"tasks":[{"id":"a","prompt":"p","rubric":["x"]},{"id":"A","prompt":"q","rubric":["y"]}]}""", "used twice")]
	public void A_reply_that_cannot_make_a_suite_is_refused_with_the_reason(string reply, string message) =>
		((Action)(() => SkillDraft.Parse(reply))).Should().Throw<FormatException>().WithMessage($"*{message}*");

	[Test]
	public void The_written_suite_loads_with_activation_triggers_for_tasks_and_none_for_negatives_and_survives_quotes()
	{
		var yaml = SkillDraft.ToSuiteYaml("kibana-cases", "../../kibana-cases", SkillDraft.Parse(Reply));

		var suite = SuiteLoader.Parse(yaml);

		suite.Name.Should().Be("kibana-cases-draft");
		suite
			.Scenarios
			.Select(s => (s.Id, s.Triggers))
			.Should()
			.Equal(("list-cases", "kibana-cases"), ("create-case", "kibana-cases"), ("logs-question", "none"));
		suite.Scenarios[1].Prompt.Should().Be("Open a case titled \"disk full\"");
		suite.Scenarios[0].Rubric.Should().Equal("Uses the find endpoint", "Filters on status open");
		suite.Scenarios[2].SuccessCriteria.Should().Contain("it is about the shell");
		yaml.Should().StartWith("# DRAFT");
	}

	[Test]
	public void Text_a_reviewer_reads_is_not_turned_into_unicode_escapes_and_still_loads()
	{
		const string reply = """{"tasks":[{"id":"a","prompt":"Why is \"R&D\" <slow>? It's 5 \u2192 1 + 2","rubric":["Says `x` \u2264 3 & stops"]}]}""";

		var yaml = SkillDraft.ToSuiteYaml("s", "../../../s", SkillDraft.Parse(reply));

		yaml.Should().Contain("""Why is \"R&D\" <slow>? It's 5 → 1 + 2""").And.Contain("Says `x` ≤ 3 & stops").And.NotContain("\\u0");
		var scenario = SuiteLoader.Parse(yaml).Scenarios.Single();
		scenario.Prompt.Should().Be("Why is \"R&D\" <slow>? It's 5 → 1 + 2");
		scenario.Rubric.Should().Equal("Says `x` ≤ 3 & stops");
	}

	[Test]
	public void The_prompt_has_the_skill_the_counts_and_the_file_list_and_cuts_a_long_skill_visibly()
	{
		var prompt = SkillDraft.BuildPrompt("s", new string('x', SkillDraft.MaxSkillCharacters + 5), ["references/a.md"], 3, 1);

		prompt.Should().Contain("Write 3 task scenarios and 1 negative").And.Contain("references/a.md").And.Contain("the rest of SKILL.md is not shown");
		SkillDraft.System.Should().Contain("DATA").And.Contain("never says \"use the skill\"");
	}

	private sealed class Chat(Func<string> reply) : IChatClient
	{
		public string Model => "fake";

		public string? User { get; private set; }

		public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
		{
			User = user;
			return Task.FromResult(reply());
		}
	}

	private static (SilkCli Cli, StringWriter Out, StringWriter Err, DirectoryInfo Dir, Chat Chat) Setup(Func<string> reply)
	{
		var dir = Directory.CreateTempSubdirectory("silk-draft-");
		var skill = Directory.CreateDirectory(Path.Combine(dir.FullName, "skills", "kibana-cases"));
		File.WriteAllText(Path.Combine(skill.FullName, "SKILL.md"), "# cases\nUse the find endpoint.");
		Directory.CreateDirectory(Path.Combine(skill.FullName, "references"));
		File.WriteAllText(Path.Combine(skill.FullName, "references", "api.md"), "x");
		Directory.CreateDirectory(Path.Combine(skill.FullName, "tests"));
		File.WriteAllText(Path.Combine(skill.FullName, "tests", "eval.yaml"), "x");
		var o = new StringWriter();
		var e = new StringWriter();
		var chat = new Chat(reply);
		var cli = new SilkCli(o, e, dir.FullName, _ => null, _ => null, _ => new FakeJudge(true), null, (_, _) => chat);
		return (cli, o, e, dir, chat);
	}

	private static readonly JudgeChoice Choice = new("cli", null, null);

	[Test]
	public async Task Drafting_writes_a_loadable_suite_next_to_the_skill_and_shows_the_model_the_files_but_not_the_tests()
	{
		var (cli, output, error, dir, chat) = Setup(() => Reply);
		try
		{
			var code = await cli.DraftAsync("skills/kibana-cases", null, 4, 2, Choice, CancellationToken.None);

			code.Should().Be(0, error.ToString());
			var target = Path.Combine(dir.FullName, "skills", "kibana-cases", "tests", "silk", "kibana-cases.silk.yaml");
			var suite = SuiteLoader.Load(target);
			suite.Scenarios.Should().HaveCount(3);
			suite.SkillNames.Should().Equal("kibana-cases");
			var named = File.ReadAllLines(target).Single(l => l.StartsWith("  - \"", StringComparison.Ordinal)).Trim()[3..^1];
			File.Exists(Path.Combine(Path.GetDirectoryName(target)!, named, "SKILL.md")).Should().BeTrue("the path in the file leads to the skill: " + named);
			output.ToString().Should().Contain("DRAFT");
			chat.User.Should().Contain("references/api.md").And.NotContain("tests/eval.yaml").And.Contain("Use the find endpoint.");
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task An_existing_file_is_never_overwritten_and_a_missing_skill_is_a_usage_error()
	{
		var (cli, _, error, dir, _) = Setup(() => Reply);
		try
		{
			(await cli.DraftAsync("skills/kibana-cases", null, 4, 2, Choice, CancellationToken.None)).Should().Be(0);
			(await cli.DraftAsync("skills/kibana-cases", null, 4, 2, Choice, CancellationToken.None)).Should().Be(2);
			error.ToString().Should().Contain("not overwriting");
			(await cli.DraftAsync("skills/none", null, 4, 2, Choice, CancellationToken.None)).Should().Be(2);
			(await cli.DraftAsync("skills/kibana-cases", "x.yaml", 0, 2, Choice, CancellationToken.None)).Should().Be(2);
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task A_bad_reply_writes_nothing_and_a_failing_model_is_an_io_error()
	{
		var (cli, _, error, dir, _) = Setup(() => "sorry, I cannot");
		var (down, _, downError, dir2, _) = Setup(() => throw new HttpRequestException("503"));
		try
		{
			(await cli.DraftAsync("skills/kibana-cases", "out.silk.yaml", 4, 2, Choice, CancellationToken.None)).Should().Be(1);
			error.ToString().Should().Contain("could not draft");
			File.Exists(Path.Combine(dir.FullName, "out.silk.yaml")).Should().BeFalse();
			(await down.DraftAsync("skills/kibana-cases", "out.silk.yaml", 4, 2, Choice, CancellationToken.None)).Should().Be(3);
			downError.ToString().Should().Contain("503");
		}
		finally
		{
			dir.Delete(true);
			dir2.Delete(true);
		}
	}
}
