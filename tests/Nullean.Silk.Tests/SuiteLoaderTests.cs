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
		suite.Mcp.Should().ContainSingle().Which.Should().Match<McpServerSpec>(m => m.Name == "echo" && m.Type == "stdio" && m.Command == "./echo-mcp.sh");
		suite.Scenarios.Select(s => s.Id).Should().Equal("uses-the-tool", "skips-the-tool");
		suite.Scenarios[0].Checks.Should().Equal(new CalledCheck("echo/shout"), new MaxTurnsCheck(6));
		suite.Scenarios[1].Checks.Should().Equal(new NotCalledCheck("shout"));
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
	[Arguments("scenarios: []", "needs a name")]
	[Arguments("name: s", "needs scenarios")]
	[Arguments("name: s\nscenarios: []", "no scenarios")]
	[Arguments("name: s\nscenarios:\n  - id: a\n    success_criteria: c", "needs a prompt")]
	[Arguments("name: s\nscenarios:\n  - id: a\n    prompt: p", "needs success_criteria")]
	[Arguments("name: s\nscenarios:\n  - prompt: p\n    success_criteria: c", "needs an id")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}\n  - {id: a, prompt: p, success_criteria: c}", "duplicate scenario id 'a'")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, checks: [{called_not: x}]}", "unknown check 'called_not'")]
	[Arguments("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c, checks: [{max_turns: lots}]}", "must be an integer")]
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
