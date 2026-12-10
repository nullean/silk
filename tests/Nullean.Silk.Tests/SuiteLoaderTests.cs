using AwesomeAssertions;
using Nullean.Silk.Model;

namespace Nullean.Silk.Tests;

public class SuiteLoaderTests
{
	private const string Minimal = """
		name: s
		scenarios:
		  - id: a
		    prompt: p
		    success_criteria: c
		""";

	[Test]
	public void The_hello_example_loads()
	{
		var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../examples/hello/hello.silk.yaml"));
		var suite = SuiteLoader.Load(path);

		suite.Name.Should().Be("hello");
		suite
			.Mcp
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Match<McpServerSpec>(m => m.Name == "echo" && m.Type == "stdio" && m.Command == "silk" && m.Args.SequenceEqual(new[] { "demo-mcp" }));
		suite.Scenarios.Select(s => s.Id).Should().Equal("uses-the-tool", "skips-the-tool");
		suite.Scenarios[0].Checks.Should().Equal(new CalledCheck("echo/shout"));
		suite.Scenarios[1].Checks.Should().Equal(new NotCalledCheck("shout"));
	}

	[Test]
	public void A_scenario_may_be_graded_by_checks_or_triggers_alone()
	{
		var suite = SuiteLoader.Parse(
			"""
			name: s
			scenarios:
			  - {id: a, prompt: p, checks: [{called: x}]}
			  - {id: b, prompt: p, triggers: some-skill}
			  - {id: c, prompt: p, triggers: none}
			"""
		);

		suite.Scenarios.Select(x => x.Criteria.Count).Should().Equal(0, 0, 0);
	}

	[Test]
	public void Defaults_apply_when_a_suite_is_minimal()
	{
		var suite = SuiteLoader.Parse(Minimal);

		suite.MaxTurns.Should().Be(12);
		suite.TimeoutSeconds.Should().Be(300);
		suite.Mcp.Should().BeEmpty();
		suite.Scenarios.Single().Checks.Should().BeEmpty();
	}

	[Test]
	public void A_rubric_loads_and_can_stand_in_for_success_criteria()
	{
		var suite = SuiteLoader.Parse("name: s\nscenarios:\n  - id: a\n    prompt: p\n    rubric:\n      - first\n      - second");

		suite.Scenarios.Single().Rubric.Should().Equal("first", "second");
		suite.Scenarios.Single().Criteria.Should().Equal("first", "second");
	}

	[Test]
	public void Success_criteria_and_a_rubric_are_both_graded_rubric_first()
	{
		var suite = SuiteLoader.Parse("name: s\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: overall\n    rubric: [first]");

		suite.Scenarios.Single().Criteria.Should().Equal("first", "overall");
	}

	[Test]
	public void Blank_success_criteria_is_not_a_criterion_and_real_ones_are_trimmed()
	{
		new Scenario("a", "p", "   ", [], [], [], ["r"]).Criteria.Should().Equal("r");
		new Scenario("a", "p", "  overall  ", [], [], []).Criteria.Should().Equal("overall");
	}

	[Test]
	public void An_empty_rubric_item_is_a_format_error() =>
		((Action)(() => SuiteLoader.Parse("name: s\nscenarios:\n  - id: a\n    prompt: p\n    rubric: [first, \"\"]")))
			.Should()
			.Throw<FormatException>()
			.WithMessage("*empty rubric item*");

	[Test]
	public void Hooks_and_http_servers_with_headers_load()
	{
		var suite = SuiteLoader.Parse(
			"""
			name: s
			environment:
			  mcp:
			    es: {type: http, url: "env:MCP_URL", headers: {Authorization: "Bearer env:MCP_TOKEN"}}
			  hooks: {setup: [./up.sh], teardown: ./down.sh}
			scenarios:
			  - id: a
			    prompt: p
			    success_criteria: c
			    setup: [./seed.sh]
			"""
		);

		suite.Mcp.Single().Headers["Authorization"].Should().Be("Bearer env:MCP_TOKEN");
		suite.Setup.Should().Equal("./up.sh");
		suite.Teardown.Should().Equal("./down.sh");
		suite.Scenarios.Single().Setup.Should().Equal("./seed.sh");
	}

	[Test]
	public void A_scenario_may_set_its_own_trials_and_otherwise_has_none()
	{
		var suite = SuiteLoader.Parse(
			"name: s\ntrials: 3\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, trials: 5}\n  - {id: b, prompt: p, success_criteria: c}"
		);
		suite.Scenarios.Select(x => x.Trials).Should().Equal(5, null);
		suite.Trials.Should().Be(3);
	}

	[Test]
	[Arguments("scenarios: []", "needs a name")]
	[Arguments("name: s", "needs scenarios")]
	[Arguments("name: s\nscenarios: []", "no scenarios")]
	[Arguments("name: s\nscenarios:\n  - id: a\n    success_criteria: c", "needs a prompt")]
	[Arguments("name: s\nscenarios:\n  - id: a\n    prompt: p", "nothing would grade it")]
	[Arguments("name: s\nscenarios:\n  - prompt: p\n    success_criteria: c", "needs an id")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}\n  - {id: a, prompt: p, success_criteria: c}", "duplicate scenario id 'a'")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, checks: [{called_not: x}]}", "unknown check 'called_not'")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, checks: [{max_turns: lots}]}", "must be an integer")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, trials: 0}", "scenario 'a': trials must be at least 1")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, trials: many}", "must be an integer")]
	[Arguments("name: s\nenvironment:\n  mcp:\n    x: {type: stdio}\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}", "needs a command")]
	[Arguments("name: s\nenvironment:\n  mcp:\n    x: {type: http}\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}", "needs a url")]
	[Arguments("name: s\nenvironment:\n  mcp:\n    x: {type: carrier-pigeon, url: u}\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}", "must be http, sse or stdio")]
	public void An_invalid_suite_is_a_format_error_that_says_what_is_wrong(string yaml, string message) =>
		((Action)(() => SuiteLoader.Parse(yaml))).Should().Throw<FormatException>().WithMessage($"*{message}*");

	[Test]
	public void A_file_error_names_the_file()
	{
		var path = Path.Combine(Path.GetTempPath(), "silk-bad-" + Guid.NewGuid().ToString("N") + ".silk.yaml");
		File.WriteAllText(path, "name: s");
		try
		{
			((Action)(() => SuiteLoader.Load(path))).Should().Throw<FormatException>().WithMessage($"{path}:*");
		}
		finally
		{
			File.Delete(path);
		}
	}
}
