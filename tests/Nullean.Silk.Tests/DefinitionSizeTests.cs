using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Checking;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>
/// <c>max_definition_tokens</c>: the size of the tool definitions a server puts in the agent's context. The surfaces are the real
/// <c>tools/list</c> answers captured for the lint tests (Fixtures/README.md), measured once per run.
/// </summary>
public class DefinitionSizeTests
{
	private static ServerSurface Elastic() =>
		new(
			"docs",
			"docs-mcp",
			"2025-06-18",
			[
				.. ((JsonArray)JsonNode.Parse(McpInspector.SseData(Fixture("mcp/elastic-docs.tools-list.sse")).Single())!["result"]!["tools"]!).Select(
					t => new ToolDefinition(
						t!["name"]!.GetValue<string>(),
						t["description"]?.GetValue<string>(),
						t["inputSchema"]?.DeepClone(),
						t["annotations"] as JsonObject,
						(JsonObject)t.DeepClone()
					)
				),
			]
		);

	private static McpServerSpec Server(string name) =>
		new(name, "http", "https://x/mcp", null, [], new Dictionary<string, string>(), new Dictionary<string, string>());

	private static Task<DefinitionSizes> Measure(params string[] names) =>
		DefinitionSizes.MeasureAsync(
			names.Select(Server),
			".",
			_ => null,
			s => s.Name == "down"
				? throw new McpInspectException("MCP server 'down' did not answer within 30 seconds.")
				: Task.FromResult(Elastic() with { Server = s.Name })
		);

	private static IReadOnlyList<string> Check(MaxDefinitionTokensCheck check, DefinitionSizes? sizes) =>
		StructuralCheck.Violations(Scenario([check]), Run([]), null, null, sizes);

	[Test]
	public async Task A_server_within_the_limit_passes_and_one_over_fails_with_its_size()
	{
		var sizes = await Measure("docs");
		var size = sizes.Tokens["docs"];

		size.Should().BeInRange(2000, 2300, "the capture has nine tools of about 2,100 tokens");
		Check(new MaxDefinitionTokensCheck(size, "docs"), sizes).Should().BeEmpty("the limit is inclusive");
		Check(new MaxDefinitionTokensCheck(size - 1, "docs"), sizes)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain($"about {size} tokens")
			.And
			.Contain($"allowed {size - 1}");
	}

	[Test]
	public async Task Without_a_server_name_the_servers_are_counted_together()
	{
		var sizes = await Measure("a", "b");
		var one = sizes.Tokens["a"];

		Check(new MaxDefinitionTokensCheck(one * 2), sizes).Should().BeEmpty();
		Check(new MaxDefinitionTokensCheck((one * 2) - 1), sizes).Should().ContainSingle().Which.Should().Contain("the suite's servers");
		Check(new MaxDefinitionTokensCheck(one, "a"), sizes).Should().BeEmpty("a named server is measured alone");
	}

	[Test]
	public async Task A_server_that_cannot_be_inspected_fails_the_check_with_the_reason_instead_of_passing()
	{
		var sizes = await Measure("docs", "down");

		sizes.Errors.Should().ContainKey("down");
		Check(new MaxDefinitionTokensCheck(100_000), sizes)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("'down' could not be inspected")
			.And
			.Contain("did not answer");
		Check(new MaxDefinitionTokensCheck(100_000, "docs"), sizes).Should().BeEmpty("the named server answered");
	}

	[Test]
	public async Task A_server_the_suite_does_not_have_fails_the_check()
	{
		var sizes = await Measure("docs");

		Check(new MaxDefinitionTokensCheck(100_000, "nope"), sizes).Should().ContainSingle().Which.Should().Contain("no server 'nope'");
	}

	[Test]
	public void With_no_measurement_the_check_fails_saying_so() =>
		Check(new MaxDefinitionTokensCheck(100_000), null).Should().ContainSingle().Which.Should().Contain("was not measured");

	[Test]
	public async Task The_trial_runner_measures_once_for_every_trial_of_a_run_and_only_when_a_scenario_asks()
	{
		var inspected = 0;
		var runner = new TrialRunner(new FakeAgent(_ => Run([])), new FakeJudge(true), _ => null, TextWriter.Null, inspectServer: s =>
		{
			Interlocked.Increment(ref inspected);
			return Task.FromResult(Elastic() with { Server = s.Name });
		});
		var suite = SuiteLoader.Parse(
			"""
			name: defs
			environment:
			  mcp:
			    docs: {type: http, url: "https://x/mcp"}
			scenarios:
			  - id: asks
			    prompt: p
			    success_criteria: c
			    checks:
			      - max_definition_tokens: 10
			  - id: plain
			    prompt: p
			    success_criteria: c
			"""
		);

		suite.Mcp.Should().ContainSingle();
		var plain = await runner.RunAsync(suite, ".", suite.Scenarios[1], CancellationToken.None);
		inspected.Should().Be(0, "a scenario that does not ask never starts the servers");
		var first = await runner.RunAsync(suite, ".", suite.Scenarios[0], CancellationToken.None);
		var second = await runner.RunAsync(suite, ".", suite.Scenarios[0], CancellationToken.None);

		first.Verdict.Reasons.Should().NotContain("did not run");
		inspected.Should().Be(1, "the second trial reuses the first measurement");
		first.StructuralViolations.Should().ContainSingle().Which.Should().Contain("allowed 10");
		second.StructuralViolations.Should().ContainSingle();
		plain.StructuralViolations.Should().BeEmpty();
	}

	// ----- the suite file

	[Test]
	[Arguments("max_definition_tokens: 3000", 3000, null)]
	[Arguments("max_definition_tokens: {server: docs, tokens: 2500}", 2500, "docs")]
	public void Both_forms_are_read(string check, int tokens, string? server) =>
		Load(check).Checks.Single().Should().Be(new MaxDefinitionTokensCheck(tokens, server));

	[Test]
	[Arguments("max_definition_tokens: 0")]
	[Arguments("max_definition_tokens: lots")]
	[Arguments("max_definition_tokens: {server: docs}")]
	[Arguments("max_definition_tokens: {tokens: 5, servr: docs}")]
	public void A_bad_limit_is_refused_when_the_suite_loads(string check) => Assert.Throws<FormatException>(() => Load(check));

	private static Scenario Load(string check) =>
		SuiteLoader.Parse($"name: s\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c\n    checks:\n      - {check}\n").Scenarios[0];
}
