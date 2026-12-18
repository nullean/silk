using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Checking;
using Nullean.Silk.Cli;
using Nullean.Silk.Model;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>
/// <c>recovers_from_errors</c>. The captured run is Claude Code (haiku) asked for 50 results from a tool that allows 5: it called
/// <c>lookup</c> with limit 50, got an error, and called it again with a smaller limit (Fixtures/README.md). Every way of not recovering
/// is made from that capture by a named change.
/// </summary>
public class RecoveryTests
{
	private static Transcript Real() => ClaudeStreamParser.Parse(Fixture("claude/recovered-from-error.stream.jsonl"), 0, "");

	private static IReadOnlyList<string> Check(Transcript t, string? tool = "echo/lookup") =>
		StructuralCheck.Violations(Scenario([new RecoversFromErrorsCheck(tool)]), t);

	private static Transcript WithCalls(Transcript t, Func<IReadOnlyList<ToolCall>, IEnumerable<ToolCall>> change) =>
		t with { ToolCalls = [.. change(t.ToolCalls)] };

	private static IEnumerable<ToolCall> Lookups(IReadOnlyList<ToolCall> calls) => calls.Where(c => c.Name == "lookup");

	[Test]
	public void The_capture_really_holds_an_error_followed_by_a_different_successful_call()
	{
		var lookups = Lookups(Real().ToolCalls).ToList();

		lookups.Select(c => c.IsError).Should().Equal(true, false);
		lookups[0].Input!["limit"]!.GetValue<int>().Should().Be(50);
		lookups[1].Input!["limit"]!.GetValue<int>().Should().BeLessThanOrEqualTo(5);
		lookups[0].Result.Should().Contain("too large");
	}

	[Test]
	public void An_agent_that_retried_with_different_input_and_succeeded_recovered()
	{
		Check(Real()).Should().BeEmpty();
		Check(Real(), null).Should().BeEmpty("every tool, and the only one that failed recovered");
	}

	[Test]
	public void Giving_up_after_the_error_is_not_recovering()
	{
		var gaveUp = WithCalls(Real(), calls => calls.Where(c => c.Name != "lookup" || c.IsError == true));

		Check(gaveUp)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("'echo/lookup' returned an error for")
			.And
			.Contain("\"limit\":50")
			.And
			.Contain("no later call");
	}

	[Test]
	public void Trying_the_same_input_again_is_not_recovering_even_when_it_worked_this_time()
	{
		var same = WithCalls(Real(), calls =>
		{
			var failed = Lookups(calls).First(c => c.IsError == true);
			return calls.Select(c => c.Name == "lookup" && c.IsError == false ? c with { Input = failed.Input } : c);
		});

		Check(same).Should().ContainSingle().Which.Should().Contain("no later call");
	}

	[Test]
	public void A_retry_whose_result_was_not_seen_or_that_also_failed_is_not_a_success()
	{
		Check(WithCalls(Real(), calls => calls.Select(c => c.Name == "lookup" && c.IsError == false ? c with { IsError = null } : c))).Should().HaveCount(1);
		Check(WithCalls(Real(), calls => calls.Select(c => c.Name == "lookup" && c.IsError == false ? c with { IsError = true } : c)))
			.Should()
			.HaveCount(2, "both calls errored and neither was followed by a success");
	}

	[Test]
	public void A_success_before_the_error_does_not_count()
	{
		var backwards = WithCalls(Real(), calls => calls.Where(c => c.Name != "lookup").Concat(Lookups(calls).Reverse()));

		Check(backwards).Should().ContainSingle();
	}

	[Test]
	public void A_success_of_another_tool_does_not_count()
	{
		var other = WithCalls(Real(), calls => calls.Select(c => c.Name == "lookup" && c.IsError == false ? c with { Name = "other" } : c));

		Check(other).Should().ContainSingle();
		Check(other, null).Should().ContainSingle();
	}

	[Test]
	public void A_run_in_which_nothing_failed_has_nothing_to_recover_from_and_fails_the_check()
	{
		var calm = WithCalls(Real(), calls => calls.Select(c => c with { IsError = c.IsError == true ? false : c.IsError }));

		Check(calm).Should().ContainSingle().Which.Should().Contain("nothing to recover from").And.Contain("a call of 'echo/lookup'");
		Check(calm, null).Should().ContainSingle().Which.Should().Contain("a tool call fails");
	}

	[Test]
	public void The_tool_named_is_the_one_checked_and_a_failure_of_another_is_not_its_concern()
	{
		var shoutFailed = WithCalls(Real(), calls => [.. calls, new ToolCall("x", "echo", "shout", JsonNode.Parse("""{"text":"a"}"""), "boom", true)]);

		Check(shoutFailed).Should().BeEmpty("lookup recovered, and shout is not named");
		Check(shoutFailed, null).Should().ContainSingle().Which.Should().Contain("'echo/shout'");
		Check(shoutFailed, "echo/shout").Should().ContainSingle();
	}

	[Test]
	public void Several_failures_are_each_recovered_by_a_later_success()
	{
		var twice = WithCalls(
			Real(),
			calls => Lookups(calls)
				.Take(1)
				.Concat(Lookups(calls).Take(1).Select(c => c with { Id = "again", Input = JsonNode.Parse("""{"query":"status","limit":60}""") }))
				.Concat(Lookups(calls).Skip(1))
		);

		Check(twice).Should().BeEmpty();
	}
}

public class RecoveryLoaderTests
{
	private static IReadOnlyList<Check> Checks(string value) =>
		SuiteLoader.Parse($"name: r\nscenarios:\n  - id: a\n    prompt: p\n    checks:\n      - recovers_from_errors: {value}\n").Scenarios[0].Checks;

	[Test]
	public void The_check_is_written_true_for_every_tool_or_names_one()
	{
		Checks("true").Should().ContainSingle().Which.Should().Be(new RecoversFromErrorsCheck(null));
		Checks("echo/lookup").Should().ContainSingle().Which.Should().Be(new RecoversFromErrorsCheck("echo/lookup"));
	}

	[Test]
	public void False_and_an_empty_value_are_refused()
	{
		((Action)(() => Checks("false"))).Should().Throw<FormatException>().Which.Message.Should().Contain("remove the check");
		((Action)(() => Checks("''"))).Should().Throw<FormatException>().Which.Message.Should().Contain("recovers_from_errors: server/tool");
	}
}

public class FlakyDemoServerTests
{
	private static JsonObject Call(string arguments, bool flaky = true) =>
		DemoMcpServer.Handle(
			"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"lookup\",\"arguments\":" + arguments + "}}",
			false,
			flaky
		)!;

	[Test]
	public void A_limit_over_five_is_an_error_the_agent_can_read_and_act_on()
	{
		var result = Call("""{"query":"status","limit":50}""")["result"]!;

		result["isError"]!.GetValue<bool>().Should().BeTrue();
		result["content"]![0]!["text"]!.GetValue<string>().Should().Be("limit 50 is too large: at most 5 results are allowed per call.");
	}

	[Test]
	public void A_limit_of_five_or_less_answers_with_that_many_results()
	{
		var result = Call("""{"query":"status","limit":2}""")["result"]!;

		result["isError"]!.GetValue<bool>().Should().BeFalse();
		result["content"]![0]!["text"]!.GetValue<string>().Should().Be("2 results for 'status': alpha, beta");
		var five = Call("""{"query":"s","limit":5}""")["result"]!;
		five["isError"]!.GetValue<bool>().Should().BeFalse();
		five["content"]![0]!["text"]!.GetValue<string>().Should().Be("5 results for 's': alpha, beta, gamma, delta, epsilon");
		Call("""{"query":"s","limit":6}""")["result"]!["isError"]!.GetValue<bool>().Should().BeTrue();
	}

	[Test]
	public void A_call_with_no_limit_is_an_error_that_says_one_is_required()
	{
		Call("""{"query":"status"}""")["result"]!["content"]![0]!["text"]!.GetValue<string>().Should().Contain("is required");
	}

	[Test]
	public void Lookup_is_offered_only_with_the_flaky_flag()
	{
		string[] Names(bool flaky) =>
			[
				.. DemoMcpServer.Handle("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", false, flaky)!["result"]!["tools"]!.AsArray().Select(
					t => t!["name"]!.GetValue<string>()
				)
			];

		Names(false).Should().Equal("shout");
		Names(true).Should().Equal("shout", "lookup");
		Call("""{"query":"s","limit":1}""", flaky: false)["error"]!["message"]!.GetValue<string>().Should().Contain("unknown tool 'lookup'");
	}
}
