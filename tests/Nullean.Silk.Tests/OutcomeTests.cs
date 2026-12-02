using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Checking;
using Nullean.Silk.Cli;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using TUnit.Core;
using TUnit.Core.Enums;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class CapCheckTests
{
	private static Scenario With(Check check) => Scenario([check]);

	private static Transcript Used(double? cost = null, long? input = null, long? output = null) => Run([], new Usage(input, output, null, cost, null, null));

	[Test]
	public void A_run_over_the_cost_cap_is_a_violation_and_one_within_it_is_not()
	{
		StructuralCheck.Violations(With(new MaxCostCheck(0.5)), Used(cost: 0.6)).Should().ContainSingle().Which.Should().Contain("more than the allowed $0.5");
		StructuralCheck.Violations(With(new MaxCostCheck(0.5)), Used(cost: 0.5)).Should().BeEmpty();
	}

	[Test]
	public void A_cost_cap_cannot_be_checked_when_the_agent_reports_no_cost_so_it_fails_rather_than_pass() =>
		StructuralCheck.Violations(With(new MaxCostCheck(1)), Used()).Should().ContainSingle().Which.Should().Contain("did not report a cost");

	[Test]
	public void The_token_cap_counts_input_plus_output()
	{
		StructuralCheck
			.Violations(With(new MaxTokensCheck(100)), Used(input: 60, output: 41))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("used 101 tokens");
		StructuralCheck.Violations(With(new MaxTokensCheck(100)), Used(input: 60, output: 40)).Should().BeEmpty();
	}

	[Test]
	public void A_token_cap_cannot_be_checked_without_both_counts()
	{
		StructuralCheck.Violations(With(new MaxTokensCheck(100)), Used(input: 5)).Should().ContainSingle().Which.Should().Contain("did not report its tokens");
		StructuralCheck.Violations(With(new MaxTokensCheck(100)), Used(output: 5)).Should().ContainSingle();
		StructuralCheck.Violations(With(new MaxTokensCheck(100)), Run([])).Should().ContainSingle();
	}

	[Test]
	public void The_outcome_and_cap_checks_are_read_from_the_suite()
	{
		var suite = SuiteLoader.Parse(
			"name: s\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c\n    checks:\n      - outcome: ./check.sh --strict\n      - max_cost_usd: 0.25\n      - max_tokens: 5000"
		);

		suite.Scenarios[0].Checks.Should().Equal(new OutcomeCheck("./check.sh --strict"), new MaxCostCheck(0.25), new MaxTokensCheck(5000));
	}

	[Test]
	public void An_outcome_check_is_not_a_structural_one_so_the_pure_check_leaves_it_to_the_runner() =>
		StructuralCheck.Violations(With(new OutcomeCheck("false")), Run([])).Should().BeEmpty();
}

public class OutcomeCheckTests
{
	private static TrialRunner Runner(FakeAgent agent) => new(agent, new FakeJudge(true), _ => null, TextWriter.Null);

	[Test]
	[ExcludeOn(OS.Windows)] // uses the POSIX test command
	public async Task An_outcome_command_sees_the_files_the_agent_left_in_the_workspace_and_passes_on_exit_zero()
	{
		var scenario = Scenario([new OutcomeCheck("test -f \"$SILK_WORKSPACE/made.txt\"")]);
		var agent = new FakeAgent(spec =>
		{
			File.WriteAllText(Path.Combine(spec.WorkingDirectory, "made.txt"), "x");
			return Run([]);
		});

		var result = await Runner(agent).RunAsync(Suite(scenario), Path.GetTempPath(), scenario, CancellationToken.None);

		result.OutcomeViolations.Should().BeEmpty();
		result.Pass.Should().BeTrue();
	}

	[Test]
	public async Task A_failing_outcome_command_fails_the_scenario_whatever_the_judge_says_and_says_why()
	{
		var scenario = Scenario([new OutcomeCheck("echo nothing there >&2; exit 4")]);

		var result = await Runner(new FakeAgent(_ => Run([]))).RunAsync(Suite(scenario), Path.GetTempPath(), scenario, CancellationToken.None);

		result.Verdict.Pass.Should().BeTrue();
		result.Pass.Should().BeFalse();
		result.OutcomeViolations.Should().ContainSingle().Which.Should().Contain("exited 4").And.Contain("nothing there");
	}

	[Test]
	[ExcludeOn(OS.Windows)] // uses the POSIX test command
	public async Task An_outcome_command_gets_the_variables_the_setup_hooks_defined()
	{
		var scenario = Scenario([new OutcomeCheck("test \"$INDEX\" = orders")], setup: ["echo INDEX=orders"]);

		var result = await Runner(new FakeAgent(_ => Run([]))).RunAsync(Suite(scenario), Path.GetTempPath(), scenario, CancellationToken.None);

		result.OutcomeViolations.Should().BeEmpty();
	}

	[Test]
	public async Task Every_outcome_command_runs_and_each_failure_is_reported()
	{
		var scenario = Scenario([new OutcomeCheck("exit 1"), new OutcomeCheck("exit 0"), new OutcomeCheck("exit 2")]);

		var result = await Runner(new FakeAgent(_ => Run([]))).RunAsync(Suite(scenario), Path.GetTempPath(), scenario, CancellationToken.None);

		result.OutcomeViolations.Should().HaveCount(2);
	}

	[Test]
	public void A_scenario_result_with_an_outcome_violation_does_not_pass_and_the_report_names_it()
	{
		var result = new ScenarioResult("x", "p", Run([]), new Nullean.Silk.Judging.Verdict(true, "ok"), [], 1, ["outcome check failed: boom"]);

		result.Pass.Should().BeFalse();
		Report.Render("s", "fake", [result]).Should().Contain("**Outcome violations:** outcome check failed: boom");
	}
}

public class OutcomeCommandTests
{
	private const string Yaml =
		"name: o\nscenarios:\n  - id: one\n    prompt: p\n    success_criteria: c\n    checks:\n      - outcome: \"test -f \\\"$SILK_WORKSPACE/made.txt\\\"\"\n";

	private static SilkCli Cli(string dir, StringWriter output, bool agentWrites, Func<TrialSpec, Transcript>? run = null, bool judgePass = true) =>
		new(
			output,
			new StringWriter(),
			dir,
			_ => null,
			name => name == "fake"
				? new FakeAgent(spec =>
				{
					if (agentWrites)
						File.WriteAllText(Path.Combine(spec.WorkingDirectory, "made.txt"), "x");
					return run?.Invoke(spec) ?? Run([]);
				})
				: null,
			_ => new FakeJudge(judgePass)
		);

	[Test]
	public async Task A_saved_run_keeps_its_outcome_result_when_graded_again_because_the_workspace_is_gone()
	{
		using var dir = new TempDir();
		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(suite, Yaml);
		var runDir = Path.Combine(dir.Path, "run");
		var first = await Cli(dir.Path, new StringWriter(), agentWrites: false).RunAsync(
			suite,
			"fake",
			null,
			runDir,
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None
		);
		first.Should().Be(1);
		JsonNode.Parse(File.ReadAllText(Path.Combine(runDir, "one.trial.json")))!["outcomeViolations"]!.AsArray().Should().HaveCount(1);

		var output = new StringWriter();
		var code = await Cli(dir.Path, output, agentWrites: true).GradeAsync(
			suite,
			runDir,
			null,
			null,
			new JudgeChoice("cli", null, null),
			CancellationToken.None
		);

		code.Should().Be(1, "the recorded outcome failure still counts even though this grading run's agent would have written the file");
		File.ReadAllText(Path.Combine(runDir, "report.regrade.md")).Should().Contain("Outcome violations");
	}

	[Test]
	public async Task A_saved_run_from_before_outcome_checks_cannot_pass_a_scenario_that_has_one()
	{
		using var dir = new TempDir();
		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(suite, Yaml);
		var runDir = Path.Combine(dir.Path, "run");
		Directory.CreateDirectory(runDir);
		var transcript = Nullean.Silk.Transcripts.TranscriptJson.ToJson(Run([]));
		File.WriteAllText(
			Path.Combine(runDir, "one.trial.json"),
			new JsonObject { ["scenario"] = "one", ["agent"] = "fake", ["prompt"] = "p", ["transcript"] = transcript }.ToJsonString()
		);

		var code = await Cli(dir.Path, new StringWriter(), agentWrites: true).GradeAsync(
			suite,
			runDir,
			null,
			null,
			new JudgeChoice("cli", null, null),
			CancellationToken.None
		);

		code.Should().Be(1);
		File.ReadAllText(Path.Combine(runDir, "report.regrade.md")).Should().Contain("were not recorded");
	}

	[Test]
	public async Task The_cost_cap_stops_the_remaining_trials_and_exits_one()
	{
		using var dir = new TempDir();
		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(
			suite,
			"name: o\ntrials: 5\nscenarios:\n  - id: one\n    prompt: p\n    success_criteria: c\n  - id: two\n    prompt: p\n    success_criteria: c\n"
		);
		var output = new StringWriter();
		var cost = new Usage(1, 1, null, 0.4, 1, null);

		var code = await Cli(dir.Path, output, agentWrites: false, _ => Run([], cost)).RunAsync(
			suite,
			"fake",
			null,
			Path.Combine(dir.Path, "run"),
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None,
			null,
			1.0
		);

		code.Should().Be(1);
		output.ToString().Should().Contain("stopping: spent $1.2000").And.Contain("remaining trials were not run");
		Directory.GetFiles(Path.Combine(dir.Path, "run"), "*.trial.json").Should().HaveCount(3);
	}

	[Test]
	public async Task An_agent_that_reports_no_cost_is_said_to_escape_the_cap_and_runs_every_trial()
	{
		using var dir = new TempDir();
		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(suite, "name: o\ntrials: 3\nscenarios:\n  - id: one\n    prompt: p\n    success_criteria: c\n");
		var output = new StringWriter();

		var code = await Cli(dir.Path, output, agentWrites: false).RunAsync(
			suite,
			"fake",
			null,
			Path.Combine(dir.Path, "run"),
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None,
			null,
			0.01
		);

		code.Should().Be(0);
		output.ToString().Should().Contain("does not report a cost");
		Directory.GetFiles(Path.Combine(dir.Path, "run"), "*.trial.json").Should().HaveCount(3);
	}
}
