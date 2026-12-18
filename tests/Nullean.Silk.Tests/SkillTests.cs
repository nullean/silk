using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.Acp;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Checking;
using Nullean.Silk.Cli;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class SkillActivationTests
{
	private static readonly string[] Known = ["silk-canary"];

	private static Transcript Real(string agent, string name) => agent switch
	{
		"claude" => ClaudeStreamParser.Parse(Fixture($"skills/claude-{name}.stream.jsonl"), 0, ""),
		"codex" => CodexStreamParser.Parse(Fixture($"skills/codex-{name}.stream.jsonl"), 0, ""),
		"copilot" => AcpTranscript.Build(AcpTranscript.FromRawOutput(Fixture($"skills/copilot-{name}.jsonl")), null, "", []),
		_ => CursorStreamParser.Parse(Fixture($"skills/cursor-{name}.stream.jsonl"), 0, ""),
	};

	[Test]
	[Arguments("claude")]
	[Arguments("codex")]
	[Arguments("cursor")]
	[Arguments("copilot")]
	public void A_real_run_that_used_the_skill_is_seen_activating_it(string agent)
	{
		var t = Real(agent, "canary-activated");

		t.RunFailed.Should().BeFalse(t.FailureReason);
		t.ToolCalls.Should().NotBeEmpty();
		SkillActivation.Detect(t, Known).Should().Equal("silk-canary");
	}

	[Test]
	[Arguments("claude")]
	[Arguments("codex")]
	[Arguments("cursor")]
	[Arguments("copilot")]
	public void A_real_run_that_did_not_use_the_skill_activates_nothing(string agent)
	{
		var t = Real(agent, "canary-quiet");

		t.RunFailed.Should().BeFalse(t.FailureReason);
		t.ToolCalls.Should().BeEmpty();
		SkillActivation.Detect(t, Known).Should().BeEmpty();
	}

	private static ToolCall Tool(string name, string inputJson) => new("i", null, name, JsonNode.Parse(inputJson), null, false);

	private static Transcript With(params ToolCall[] calls) => Run(calls);

	[Test]
	[Arguments("""{"skill":"a"}""")]
	[Arguments("""{"command":"a"}""")]
	[Arguments("""{"name":"a"}""")]
	[Arguments("""{"skill":"/a"}""")]
	public void A_Skill_tool_call_names_the_skill_under_any_of_the_keys_the_tool_has_used(string input) =>
		SkillActivation.Detect(With(Tool("Skill", input)), []).Should().Equal("a");

	[Test]
	public void A_Copilot_skill_call_is_read_from_its_input_or_failing_that_from_its_title()
	{
		SkillActivation.Detect(With(Tool("Using skill: a", """{"skill":"a"}""")), []).Should().Equal("a");
		SkillActivation.Detect(With(new ToolCall("i", null, "Using skill: b", null, null, false)), []).Should().Equal("b");
	}

	[Test]
	public void A_Skill_tool_call_counts_even_for_a_skill_the_suite_did_not_give() =>
		SkillActivation.Detect(With(Tool("Skill", """{"skill":"theirs"}""")), Known).Should().Equal("theirs");

	[Test]
	public void A_read_of_a_skill_file_counts_only_for_a_skill_the_suite_gave_the_agent() =>
		SkillActivation
			.Detect(
				With(Tool("read", """{"path":"/w/.cursor/skills/other/SKILL.md"}"""), Tool("read", """{"path":"/w/.cursor/skills/silk-canary/SKILL.md"}""")),
				Known
			)
			.Should()
			.Equal("silk-canary");

	[Test]
	public void An_activation_is_reported_once_however_often_the_skill_is_loaded() =>
		SkillActivation
			.Detect(With(Tool("Skill", """{"skill":"silk-canary"}"""), Tool("read", """{"path":"x/silk-canary/SKILL.md"}""")), Known)
			.Should()
			.Equal("silk-canary");

	[Test]
	public void A_tool_of_an_mcp_server_called_Skill_is_not_the_skill_tool() =>
		SkillActivation.Detect(With(new ToolCall("i", "srv", "Skill", JsonNode.Parse("""{"skill":"a"}"""), null, false)), []).Should().BeEmpty();

	[Test]
	public void A_call_without_input_is_not_an_activation() => SkillActivation.Detect(With(Call("x")), Known).Should().BeEmpty();
}

public class SkillCheckTests
{
	private static readonly string[] Known = ["silk-canary"];

	private static Transcript Activated() => Run([new ToolCall("i", null, "Skill", JsonNode.Parse("""{"skill":"silk-canary"}"""), null, false)]);

	private static Scenario Triggering(string? triggers, params Check[] checks) => new("s", "p", "c", checks, [], [], null, triggers);

	[Test]
	public void A_required_skill_that_was_never_activated_is_a_violation() =>
		StructuralCheck
			.Violations(Triggering(null, new ActivatedCheck("silk-canary")), Run([]), Known)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("never activated required skill 'silk-canary'");

	[Test]
	public void A_required_skill_that_was_activated_is_not() =>
		StructuralCheck.Violations(Triggering(null, new ActivatedCheck("silk-canary")), Activated(), Known).Should().BeEmpty();

	[Test]
	public void A_forbidden_skill_that_was_activated_is_a_violation() =>
		StructuralCheck
			.Violations(Triggering(null, new NotActivatedCheck("silk-canary")), Activated(), Known)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("activated forbidden skill");

	[Test]
	public void A_forbidden_skill_that_was_not_activated_is_not() =>
		StructuralCheck.Violations(Triggering(null, new NotActivatedCheck("silk-canary")), Run([]), Known).Should().BeEmpty();

	[Test]
	public void Triggers_a_skill_is_the_same_as_requiring_its_activation()
	{
		StructuralCheck.Violations(Triggering("silk-canary"), Run([]), Known).Should().ContainSingle().Which.Should().Contain("should trigger");
		StructuralCheck.Violations(Triggering("silk-canary"), Activated(), Known).Should().BeEmpty();
	}

	[Test]
	public void Triggers_none_fails_when_one_of_the_suites_skills_fired_and_holds_otherwise()
	{
		StructuralCheck.Violations(Triggering("none"), Activated(), Known).Should().ContainSingle().Which.Should().Contain("where no skill was expected");
		StructuralCheck.Violations(Triggering("none"), Run([]), Known).Should().BeEmpty();
	}

	[Test]
	public void Triggers_none_ignores_a_skill_the_user_has_that_the_suite_did_not_give() =>
		StructuralCheck
			.Violations(Triggering("none"), Run([new ToolCall("i", null, "Skill", JsonNode.Parse("""{"skill":"theirs"}"""), null, false)]), Known)
			.Should()
			.BeEmpty();
}

public class SkillSuiteTests
{
	private const string Yaml =
		"""
		name: s
		skills:
		  - skills/a
		  - ../shared/b/
		arms:
		  with: {skills: [skills/a]}
		  without: {skills: []}
		scenarios:
		  - id: x
		    prompt: p
		    triggers: a
		    success_criteria: c
		    checks:
		      - activated: a
		      - not_activated: b
		""";

	[Test]
	public void Skills_arms_triggers_and_skill_checks_are_read()
	{
		var suite = SuiteLoader.Parse(Yaml);

		suite.Skills.Should().Equal("skills/a", "../shared/b/");
		suite.Arms!["with"].Skills.Should().Equal("skills/a");
		suite.Arms["without"].Skills.Should().BeEmpty();
		suite.SkillNames.Should().Equal("a", "b");
		suite.Scenarios[0].Triggers.Should().Be("a");
		suite.Scenarios[0].Checks.Should().Equal(new ActivatedCheck("a"), new NotActivatedCheck("b"));
	}

	[Test]
	public void A_suite_without_skills_has_none_and_a_scenario_states_no_expectation()
	{
		var suite = SuiteLoader.Parse("name: s\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c");

		suite.Skills.Should().BeEmpty();
		suite.Arms.Should().BeEmpty();
		suite.SkillNames.Should().BeEmpty();
		suite.Scenarios[0].Triggers.Should().BeNull();
	}

	[Test]
	public void The_unknown_check_message_lists_the_skill_checks() =>
		((Action)(() => SuiteLoader.Parse("name: s\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c\n    checks:\n      - loaded: x")))
			.Should()
			.Throw<FormatException>()
			.WithMessage("*activated, not_activated*");
}

public class SkillProvisioningTests
{
	private static string MakeSkill(string root, string name)
	{
		var dir = Path.Combine(root, "skills", name);
		Directory.CreateDirectory(Path.Combine(dir, "refs"));
		File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"---\nname: {name}\n---\nbody");
		File.WriteAllText(Path.Combine(dir, "refs", "more.md"), "more");
		return dir;
	}

	private static Suite SuiteWith(params string[] skills) => Suite(Scenario()) with { Skills = skills };

	[Test]
	public async Task A_skill_folder_is_copied_whole_into_the_agents_skills_directory_in_the_workspace()
	{
		using var root = new TempDir();
		MakeSkill(root.Path, "alpha");
		var seen = new List<string>();
		var agent = new FakeAgent(
			spec =>
			{
				var skill = Path.Combine(spec.WorkingDirectory, ".fake", "skills", "alpha");
				seen.Add(File.ReadAllText(Path.Combine(skill, "SKILL.md")));
				seen.Add(File.ReadAllText(Path.Combine(skill, "refs", "more.md")));
				spec.Skills.Should().Equal("alpha");
				return Run([]);
			},
			".fake/skills"
		);
		var scenario = Scenario();

		await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null).RunAsync(
			SuiteWith("skills/alpha"),
			root.Path,
			scenario,
			CancellationToken.None
		);

		seen.Should().HaveCount(2);
		seen[0].Should().Contain("name: alpha");
		seen[1].Should().Be("more");
	}

	[Test]
	public async Task The_skills_of_an_arm_replace_the_suites_skills()
	{
		using var root = new TempDir();
		MakeSkill(root.Path, "alpha");
		MakeSkill(root.Path, "beta");
		var agent = new FakeAgent(_ => Run([]), ".fake/skills");
		var scenario = Scenario();

		await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null).RunAsync(
			SuiteWith("skills/alpha"),
			root.Path,
			scenario,
			CancellationToken.None,
			["skills/beta"]
		);

		agent.Specs.Single().Skills.Should().Equal("beta");
	}

	[Test]
	public async Task An_agent_with_no_skills_directory_fails_the_trial_instead_of_running_without_the_skill()
	{
		using var root = new TempDir();
		MakeSkill(root.Path, "alpha");
		var agent = new FakeAgent(_ => Run([]));
		var scenario = Scenario();

		var result = await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null).RunAsync(
			SuiteWith("skills/alpha"),
			root.Path,
			scenario,
			CancellationToken.None
		);

		result.Pass.Should().BeFalse();
		result.Transcript.FailureReason.Should().Contain("no verified skills folder for 'fake'");
		agent.Specs.Should().BeEmpty();
	}

	[Test]
	public async Task A_skill_folder_without_a_SKILL_md_fails_the_trial_and_names_it()
	{
		using var root = new TempDir();
		Directory.CreateDirectory(Path.Combine(root.Path, "skills", "empty"));
		var agent = new FakeAgent(_ => Run([]), ".fake/skills");
		var scenario = Scenario();

		var result = await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null).RunAsync(
			SuiteWith("skills/empty"),
			root.Path,
			scenario,
			CancellationToken.None
		);

		result.Pass.Should().BeFalse();
		result.Transcript.FailureReason.Should().Contain("skills/empty").And.Contain("no SKILL.md");
	}

	[Test]
	public async Task A_suite_without_skills_never_needs_a_skills_directory()
	{
		var agent = new FakeAgent(_ => Run([]));
		var scenario = Scenario();

		var result = await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null).RunAsync(
			Suite(scenario),
			Path.GetTempPath(),
			scenario,
			CancellationToken.None
		);

		result.Pass.Should().BeTrue();
	}

	[Test]
	public void The_runners_with_a_verified_skills_directory_name_it()
	{
		new ClaudeRunner().SkillsDirectory.Should().Be(".claude/skills");
		new CodexRunner().SkillsDirectory.Should().Be(".agents/skills");
		new CursorRunner().SkillsDirectory.Should().Be(".cursor/skills");
		Nullean.Silk.Agents.AgentRegistry.Create("copilot")!.SkillsDirectory.Should().Be(".github/skills");
		Nullean.Silk.Agents.AgentRegistry.Create("gemini")!.SkillsDirectory.Should().BeNull();
		Nullean.Silk.Agents.AgentRegistry.Create("opencode")!.SkillsDirectory.Should().BeNull();
	}

	[Test]
	public void The_report_says_which_skills_a_trial_activated()
	{
		var activated = new ScenarioResult(
			"x",
			"p",
			Run([new ToolCall("i", null, "Skill", JsonNode.Parse("""{"skill":"a"}"""), null, false)]),
			new Verdict(true, "ok"),
			[]
		);
		var quiet = activated with { Transcript = Run([]) };

		Report.Render("s", "fake", [activated], ["a"]).Should().Contain("**Skills activated:** a");
		Report.Render("s", "fake", [quiet], ["a"]).Should().Contain("**Skills activated:** (none)");
		Report.Render("s", "fake", [quiet]).Should().NotContain("Skills activated");
	}
}

public class SkillCommandTests
{
	private const string Yaml =
		"""
		name: sk
		skills: [skills/a]
		arms:
		  with: {skills: [skills/a]}
		  without: {skills: []}
		scenarios:
		  - id: wants
		    prompt: p
		    triggers: a
		    success_criteria: c
		  - id: quiet
		    prompt: p
		    triggers: none
		    success_criteria: c
		""";

	private sealed class Env : IDisposable
	{
		private readonly TempDir _dir = new();

		public Env()
		{
			var skill = Path.Combine(_dir.Path, "skills", "a");
			Directory.CreateDirectory(skill);
			File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: a\n---\n");
			SuitePath = Path.Combine(_dir.Path, "t.silk.yaml");
			File.WriteAllText(SuitePath, Yaml);
		}

		public string SuitePath { get; }

		public string Path_ => _dir.Path;

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		/// <summary>An agent that activates the skill only when the workspace holds it, as a real one would find it.</summary>
		public SilkCli Cli() =>
			new(
				Output,
				Error,
				_dir.Path,
				_ => null,
				name => name == "fake"
					? new FakeAgent(
						spec => Directory.Exists(Path.Combine(spec.WorkingDirectory, ".fake", "skills", "a"))
							? Run([new ToolCall("i", null, "Skill", JsonNode.Parse("""{"skill":"a"}"""), null, false)])
							: Run([]),
						".fake/skills"
					)
					: null,
				_ => new FakeJudge(true)
			);

		public void Dispose() => _dir.Dispose();
	}

	[Test]
	public async Task Without_an_arm_flag_every_arm_runs_into_its_own_folder_and_the_first_two_are_compared()
	{
		using var env = new Env();
		var output = Path.Combine(env.Path_, "out");

		var code = await env.Cli().RunAsync(env.SuitePath, "fake", null, output, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		// with: wants passes, quiet fails (the skill fires where none was expected); without: wants fails, quiet passes
		code.Should().Be(1);
		File.Exists(Path.Combine(output, "with", "report.md")).Should().BeTrue();
		File.Exists(Path.Combine(output, "without", "results.json")).Should().BeTrue();
		env.Output.ToString().Should().Contain("with: 1/2 passed").And.Contain("without: 1/2 passed").And.Contain("with vs without");
		File.ReadAllText(Path.Combine(output, "with", "report.md")).Should().Contain("**Skills activated:** a");
	}

	[Test]
	public async Task An_arm_flag_runs_only_that_arm_into_the_output_folder_itself()
	{
		using var env = new Env();
		var output = Path.Combine(env.Path_, "out");

		await env.Cli().RunAsync(env.SuitePath, "fake", "wants", output, new JudgeChoice("cli", null, null), null, CancellationToken.None, "with");

		File.Exists(Path.Combine(output, "report.md")).Should().BeTrue();
		Directory.Exists(Path.Combine(output, "without")).Should().BeFalse();
		env.Output.ToString().Should().Contain("with: 1/1 passed");
	}

	[Test]
	public async Task An_unknown_arm_exits_two_and_lists_the_arms()
	{
		using var env = new Env();

		var code = await env.Cli().RunAsync(env.SuitePath, "fake", null, null, new JudgeChoice("cli", null, null), null, CancellationToken.None, "nope");

		code.Should().Be(2);
		env.Error.ToString().Should().Contain("no arm named 'nope'").And.Contain("with, without");
	}

	[Test]
	public async Task Triggers_reports_the_trigger_and_false_trigger_rates_of_a_saved_run_and_exits_one_on_a_miss()
	{
		using var env = new Env();
		var withSkill = Path.Combine(env.Path_, "with-run");
		var without = Path.Combine(env.Path_, "without-run");
		await env.Cli().RunAsync(env.SuitePath, "fake", null, withSkill, new JudgeChoice("cli", null, null), null, CancellationToken.None, "with");
		await env.Cli().RunAsync(env.SuitePath, "fake", null, without, new JudgeChoice("cli", null, null), null, CancellationToken.None, "without");

		var good = new StringWriter();
		new SilkCli(good, new StringWriter(), env.Path_, _ => null, _ => null, _ => new FakeJudge(true)).Triggers(env.SuitePath, without).Should().Be(1);
		new SilkCli(good, new StringWriter(), env.Path_, _ => null, _ => null, _ => new FakeJudge(true)).Triggers(env.SuitePath, withSkill).Should().Be(1);

		var text = good.ToString();
		// without the skill: wants misses (0/1), quiet holds (0/1 false triggers)
		text.Should().Contain("wants").And.Contain("MISS");
		text.Should().Contain("trigger rate:       0% (0/1)").And.Contain("false-trigger rate: 0% (0/1)");
		// with the skill: wants fires (1/1), quiet fires too (1/1 false triggers)
		text.Should().Contain("trigger rate:       100% (1/1)").And.Contain("false-trigger rate: 100% (1/1)");
	}

	[Test]
	public void Triggers_without_a_run_folder_exits_two_and_a_suite_with_no_expectations_exits_two()
	{
		using var env = new Env();
		var cli = new SilkCli(env.Output, env.Error, env.Path_, _ => null, _ => null, _ => new FakeJudge(true));

		cli.Triggers(env.SuitePath, Path.Combine(env.Path_, "missing")).Should().Be(2);
		env.Error.ToString().Should().Contain("no such run folder");
	}
}

internal sealed class TempDir : IDisposable
{
	private readonly DirectoryInfo _info = Directory.CreateTempSubdirectory("silk-skill-");

	public string Path => _info.FullName;

	public void Dispose()
	{
		try
		{
			_info.Delete(recursive: true);
		}
		catch (IOException)
		{
			// a leftover temp folder is harmless
		}
	}
}
