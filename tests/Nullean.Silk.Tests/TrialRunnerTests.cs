using AwesomeAssertions;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class TrialRunnerTests
{
	private static readonly string Directory_ = Path.GetTempPath();

	private static TrialRunner Runner(FakeAgent agent, FakeJudge judge, Func<string, string?>? env = null) =>
		new(agent, judge, env ?? (_ => null), TextWriter.Null);

	private static FakeAgent Agent(Transcript? transcript = null) => new(_ => transcript ?? Run([Call("shout", "echo")]));

	[Test]
	public async Task A_passing_judge_and_holding_checks_pass()
	{
		var scenario = Scenario([new CalledCheck("echo/shout")]);

		var result = await Runner(Agent(), new FakeJudge(true)).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

		result.Pass.Should().BeTrue();
	}

	[Test]
	public async Task A_scenario_with_checks_and_no_criteria_is_never_sent_to_the_judge_and_its_checks_decide()
	{
		var judge = new FakeJudge(false);

		Scenario Checks(string tool) => new("s1", "do it", null, [new CalledCheck(tool)], [], []);

		var held = Checks("echo/shout");
		var passing = await Runner(Agent(), judge).RunAsync(Suite(held), Directory_, held, CancellationToken.None);
		var broken = Checks("never/called");
		var failing = await Runner(Agent(), judge).RunAsync(Suite(broken), Directory_, broken, CancellationToken.None);

		judge.Calls.Should().Be(0);
		passing.Pass.Should().BeTrue();
		passing.Verdict.Reasons.Should().Contain("checks only");
		failing.Pass.Should().BeFalse();
		failing.StructuralViolations.Should().ContainSingle();
	}

	[Test]
	public async Task A_violated_check_fails_the_scenario_even_when_the_judge_says_pass()
	{
		var scenario = Scenario([new CalledCheck("never/called")]);
		var judge = new FakeJudge(true);

		var result = await Runner(Agent(), judge).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

		judge.Calls.Should().Be(1);
		result.Verdict.Pass.Should().BeTrue();
		result.StructuralViolations.Should().ContainSingle();
		result.Pass.Should().BeFalse();
	}

	[Test]
	public async Task A_failing_judge_fails_the_scenario_even_when_every_check_holds()
	{
		var scenario = Scenario([new CalledCheck("echo/shout")]);

		var result = await Runner(Agent(), new FakeJudge(false)).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

		result.StructuralViolations.Should().BeEmpty();
		result.Pass.Should().BeFalse();
	}

	[Test]
	public async Task A_hook_can_define_a_value_the_prompt_uses_and_the_run_id_is_built_in()
	{
		var scenario = Scenario(prompt: "index {{env.INDEX}} in run {{run_id}}", setup: ["echo INDEX=orders"]);
		var agent = Agent();

		await Runner(agent, new FakeJudge(true)).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

		agent.Specs.Single().Prompt.Should().MatchRegex("^index orders in run [0-9a-f]{8}$");
		agent.Specs.Single().Environment["INDEX"].Should().Be("orders");
	}

	[Test]
	public async Task Suite_hooks_run_before_scenario_hooks_and_the_scenario_can_see_what_they_defined()
	{
		var scenario = Scenario(prompt: "{{env.A}}", setup: ["echo A=from-scenario"]);
		var agent = Agent();

		await Runner(agent, new FakeJudge(true)).RunAsync(Suite(scenario, setup: ["echo A=from-suite"]), Directory_, scenario, CancellationToken.None);

		agent.Specs.Single().Prompt.Should().Be("from-scenario");
	}

	[Test]
	public async Task A_placeholder_no_hook_defined_fails_the_trial_instead_of_sending_it_literally()
	{
		var scenario = Scenario(prompt: "use {{env.MISSING}}");
		var agent = Agent();

		var result = await Runner(agent, new FakeJudge(true)).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

		agent.Specs.Should().BeEmpty("the agent must not run with a half-filled prompt");
		result.Pass.Should().BeFalse();
		result.Transcript.FailureReason.Should().Contain("MISSING");
	}

	[Test]
	public async Task A_failing_setup_hook_fails_the_trial_without_running_the_agent_and_still_runs_teardown()
	{
		var marker = Path.Combine(Path.GetTempPath(), "silk-teardown-" + Guid.NewGuid().ToString("N"));
		var scenario = Scenario(setup: ["exit 3"], teardown: [$"echo done > \"{marker}\""]);
		var agent = Agent();
		try
		{
			var result = await Runner(agent, new FakeJudge(true)).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

			agent.Specs.Should().BeEmpty();
			result.Pass.Should().BeFalse();
			result.Transcript.FailureReason.Should().Contain("exited 3");
			File.Exists(marker).Should().BeTrue("teardown runs whatever happened");
		}
		finally
		{
			File.Delete(marker);
		}
	}

	[Test]
	public async Task The_agent_gets_a_fresh_working_directory_that_is_removed_afterwards()
	{
		var scenario = Scenario();
		var agent = new FakeAgent(spec =>
		{
			Directory.Exists(spec.WorkingDirectory).Should().BeTrue();
			Directory.EnumerateFileSystemEntries(spec.WorkingDirectory).Should().BeEmpty();
			return Run([]);
		});

		await Runner(agent, new FakeJudge(true)).RunAsync(Suite(scenario), Directory_, scenario, CancellationToken.None);

		Directory.Exists(agent.Specs.Single().WorkingDirectory).Should().BeFalse();
	}

	[Test]
	public async Task Mcp_server_values_are_resolved_from_the_environment_and_a_relative_command_is_relative_to_the_suite()
	{
		var server = new McpServerSpec(
			"es",
			"stdio",
			null,
			"./server.sh",
			[],
			new Dictionary<string, string> { ["Authorization"] = "Bearer env:TOKEN" },
			new Dictionary<string, string>()
		);
		var scenario = Scenario();
		var agent = Agent();
		var suiteDirectory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "suite-dir"));

		await Runner(agent, new FakeJudge(true), n => n == "TOKEN" ? "s3cret" : null).RunAsync(
			Suite(scenario, [server]),
			suiteDirectory,
			scenario,
			CancellationToken.None
		);

		var resolved = agent.Specs.Single().McpServers.Single();
		resolved.Headers["Authorization"].Should().Be("Bearer s3cret");
		resolved.Command.Should().Be(Path.Combine(suiteDirectory, "server.sh"));
	}

	[Test]
	public async Task A_missing_environment_variable_fails_the_trial_naming_the_variable_but_never_a_value()
	{
		var server = new McpServerSpec(
			"es",
			"http",
			"https://x",
			null,
			[],
			new Dictionary<string, string> { ["Authorization"] = "Bearer env:TOKEN" },
			new Dictionary<string, string>()
		);
		var scenario = Scenario();
		var agent = Agent();

		var result = await Runner(agent, new FakeJudge(true)).RunAsync(Suite(scenario, [server]), Directory_, scenario, CancellationToken.None);

		agent.Specs.Should().BeEmpty();
		result.Transcript.FailureReason.Should().Contain("TOKEN is not set");
	}

	[Test]
	public async Task A_process_that_outlives_its_timeout_is_killed_and_reported()
	{
		if (OperatingSystem.IsWindows())
			return; // sleep is a POSIX tool; the kill path is the same code on every OS

		var clock = System.Diagnostics.Stopwatch.StartNew();

		var result = await ProcessRunner.RunAsync("/bin/sh", ["-c", "sleep 30"], null, null, TimeSpan.FromMilliseconds(300), CancellationToken.None);

		result.TimedOut.Should().BeTrue();
		result.ExitCode.Should().Be(-1);
		clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15), "the process must be killed, not waited out");
	}

	[Test]
	public async Task A_process_that_waits_for_input_does_not_hang_because_stdin_is_closed()
	{
		if (OperatingSystem.IsWindows())
			return;

		var result = await ProcessRunner.RunAsync("/bin/sh", ["-c", "cat; echo finished"], null, null, TimeSpan.FromSeconds(20), CancellationToken.None);

		result.TimedOut.Should().BeFalse();
		result.StdOut.Should().Contain("finished");
	}

	[Test]
	public async Task A_missing_executable_is_an_error_that_says_so()
	{
		var run = () => ProcessRunner.RunAsync("silk-no-such-binary", [], null, null, TimeSpan.FromSeconds(5), CancellationToken.None);

		(await run.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*silk-no-such-binary*");
	}
}
