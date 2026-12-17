using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Checking;
using Nullean.Silk.Model;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>Checks over what the transcript already records: a call's input, its errors, the order, repeats and the duration.</summary>
public class RecordedCheckTests
{
	private static ToolCall With(string name, string? server, string? input = null, bool? isError = false) =>
		Call(name, server) with { Input = input is null ? null : JsonNode.Parse(input), IsError = isError };

	private static IReadOnlyList<string> Violations(Check check, params ToolCall[] calls) => StructuralCheck.Violations(Scenario([check]), Run(calls));

	// --- called / not_called with an input ---

	[Test]
	public void Called_with_an_input_passes_when_one_call_has_that_text()
	{
		var check = new CalledCheck("es/search", InputContains: "orders");
		Violations(check, With("search", "es", """{"index":"logs"}"""), With("search", "es", """{"index":"orders"}""")).Should().BeEmpty();
	}

	[Test]
	public void Called_with_an_input_fails_when_no_call_has_that_text() =>
		Violations(new CalledCheck("es/search", InputContains: "orders"), With("search", "es", """{"index":"logs"}"""))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("called 'es/search' but never with an input containing 'orders'");

	[Test]
	public void An_input_on_another_tool_does_not_count()
	{
		var calls = new[] { With("search", "es", """{"index":"logs"}"""), With("count", "es", """{"index":"orders"}""") };
		Violations(new CalledCheck("es/search", InputContains: "orders"), calls).Should().ContainSingle();
	}

	[Test]
	public void An_input_text_is_case_sensitive() =>
		Violations(new CalledCheck("es/search", InputContains: "Orders"), With("search", "es", """{"index":"orders"}""")).Should().ContainSingle();

	[Test]
	public void An_input_pattern_must_match_and_both_conditions_must_hold_on_one_call()
	{
		var check = new CalledCheck("es/search", InputContains: "orders", InputMatches: "size\":\\d+");
		Violations(check, With("search", "es", """{"index":"orders","size":10}""")).Should().BeEmpty();
		// One call has the text, another has the number, none has both.
		Violations(check, With("search", "es", """{"index":"orders"}"""), With("search", "es", """{"index":"logs","size":10}""")).Should().ContainSingle();
	}

	[Test]
	public void An_input_check_on_a_call_without_arguments_fails_instead_of_passing() =>
		Violations(new CalledCheck("es/search", InputContains: "orders"), With("search", "es")).Should().ContainSingle();

	[Test]
	public void Input_text_is_compared_as_written_not_escaped() =>
		Violations(new CalledCheck("es/search", InputContains: "café"), With("search", "es", """{"q":"café"}""")).Should().BeEmpty();

	[Test]
	public void A_forbidden_input_fails_only_for_that_input()
	{
		var check = new NotCalledCheck("es/delete", InputContains: "orders");
		Violations(check, With("delete", "es", """{"index":"orders"}"""))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("forbidden input (containing 'orders')");
		Violations(check, With("delete", "es", """{"index":"tmp"}""")).Should().BeEmpty();
		Violations(check, With("search", "es", """{"index":"orders"}""")).Should().BeEmpty();
	}

	[Test]
	public void A_forbidden_input_pattern_fails_only_for_a_match()
	{
		var check = new NotCalledCheck("es/delete", InputMatches: "index\":\"(orders|users)");
		Violations(check, With("delete", "es", """{"index":"users"}""")).Should().ContainSingle().Which.Should().Contain("matching /");
		Violations(check, With("delete", "es", """{"index":"tmp"}""")).Should().BeEmpty();
	}

	[Test]
	public void A_pathological_input_pattern_fails_instead_of_hanging()
	{
		var input = $$"""{"q":"{{new string('a', 60)}}!"}""";
		Violations(new CalledCheck("es/search", InputMatches: "^(.*a+)+$"), With("search", "es", input)).Should().ContainSingle();
	}

	// --- called_before ---

	[Test]
	public void Called_before_passes_when_the_first_tool_comes_first() =>
		Violations(new CalledBeforeCheck("es/mapping", "es/write"), With("mapping", "es"), With("write", "es"), With("mapping", "es")).Should().BeEmpty();

	[Test]
	public void Called_before_fails_when_the_order_is_reversed() =>
		Violations(new CalledBeforeCheck("es/mapping", "es/write"), With("write", "es"), With("mapping", "es"))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("called 'es/write' before 'es/mapping'");

	[Test]
	public void One_call_cannot_be_both_first_and_then() =>
		Violations(new CalledBeforeCheck("es/write", "write"), With("write", "es")).Should().ContainSingle();

	[Test]
	public void Called_before_fails_instead_of_passing_when_either_tool_was_never_called()
	{
		Violations(new CalledBeforeCheck("es/mapping", "es/write"), With("write", "es"))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("'es/mapping' was never called");
		Violations(new CalledBeforeCheck("es/mapping", "es/write"), With("mapping", "es"))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("'es/write' was never called");
		Violations(new CalledBeforeCheck("es/mapping", "es/write")).Should().ContainSingle();
	}

	// --- max_calls ---

	[Test]
	public void Max_calls_counts_every_call_without_a_tool()
	{
		var calls = new[] { With("a", "s"), With("b", "s"), With("c", "s") };
		Violations(new MaxCallsCheck(null, 3), calls).Should().BeEmpty();
		Violations(new MaxCallsCheck(null, 2), calls).Should().ContainSingle().Which.Should().Contain("made 3 tool calls, more than the allowed 2");
	}

	[Test]
	public void Max_calls_with_a_tool_counts_only_that_tool()
	{
		var calls = new[] { With("search", "es"), With("search", "es"), With("count", "es") };
		Violations(new MaxCallsCheck("es/search", 2), calls).Should().BeEmpty();
		Violations(new MaxCallsCheck("search", 1), calls).Should().ContainSingle().Which.Should().Contain("made 2 calls to 'search'");
	}

	[Test]
	public void Max_calls_of_zero_forbids_any_call() => Violations(new MaxCallsCheck(null, 0), With("a", "s")).Should().ContainSingle();

	// --- max_tool_errors ---

	[Test]
	public void Max_tool_errors_counts_calls_that_came_back_as_errors()
	{
		var calls = new[] { With("a", "s", isError: true), With("b", "s", isError: true), With("c", "s") };
		Violations(new MaxToolErrorsCheck(2), calls).Should().BeEmpty();
		Violations(new MaxToolErrorsCheck(1), calls)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("2 tool call(s) returned an error, more than the allowed 1");
	}

	[Test]
	public void A_call_whose_result_was_not_seen_is_not_counted_as_an_error() =>
		Violations(new MaxToolErrorsCheck(0), With("a", "s", isError: null)).Should().BeEmpty();

	// --- no_repeated_calls ---

	[Test]
	public void The_same_tool_with_the_same_input_twice_is_a_repeat()
	{
		var violations = Violations(
			new NoRepeatedCallsCheck(),
			With("search", "es", """{"q":"x"}"""),
			With("count", "es"),
			With("search", "es", """{"q":"x"}""")
		);
		violations.Should().ContainSingle().Which.Should().Contain("called 'es/search' 2 times with the same input");
	}

	[Test]
	public void A_different_input_or_a_different_server_is_not_a_repeat()
	{
		Violations(new NoRepeatedCallsCheck(), With("search", "es", """{"q":"x"}"""), With("search", "es", """{"q":"y"}""")).Should().BeEmpty();
		Violations(new NoRepeatedCallsCheck(), With("search", "es", """{"q":"x"}"""), With("search", "other", """{"q":"x"}""")).Should().BeEmpty();
	}

	[Test]
	public void Two_calls_without_arguments_to_the_same_tool_are_a_repeat() =>
		Violations(new NoRepeatedCallsCheck(), With("list", "es"), With("list", "es")).Should().ContainSingle();

	// --- max_duration_seconds ---

	private static Transcript Lasting(double? seconds) =>
		Run([], seconds is null ? null : new Usage(null, null, null, null, null, TimeSpan.FromSeconds(seconds.Value)));

	[Test]
	public void A_run_inside_the_duration_passes_and_a_longer_one_fails()
	{
		StructuralCheck.Violations(Scenario([new MaxDurationCheck(60)]), Lasting(60)).Should().BeEmpty();
		StructuralCheck
			.Violations(Scenario([new MaxDurationCheck(60)]), Lasting(61.5))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("took 61.5 seconds, more than the allowed 60");
	}

	[Test]
	public void An_unreported_duration_fails_instead_of_passing() =>
		StructuralCheck
			.Violations(Scenario([new MaxDurationCheck(60)]), Lasting(null))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("did not report a duration");

	// --- the suite file ---

	private static IReadOnlyList<Check> Checks(string checks) =>
		SuiteLoader.Parse($"name: s\nscenarios:\n  - {{id: a, prompt: p, checks: [{checks}]}}").Scenarios[0].Checks;

	[Test]
	public void The_long_forms_load()
	{
		Checks("{called: {tool: es/search, input_contains: orders, input_matches: 'size.*10'}}")
			.Should()
			.Equal(new CalledCheck("es/search", "orders", "size.*10"));
		Checks("{not_called: {tool: delete, input_contains: orders}}").Should().Equal(new NotCalledCheck("delete", "orders"));
		Checks("{called_before: {first: a/x, then: b/y}}").Should().Equal(new CalledBeforeCheck("a/x", "b/y"));
		Checks("{max_calls: 6}").Should().Equal(new MaxCallsCheck(null, 6));
		Checks("{max_calls: {tool: es/search, count: 3}}").Should().Equal(new MaxCallsCheck("es/search", 3));
		Checks("{max_tool_errors: 0}").Should().Equal(new MaxToolErrorsCheck(0));
		Checks("{no_repeated_calls: true}").Should().Equal(new NoRepeatedCallsCheck());
		Checks("{max_duration_seconds: 90.5}").Should().Equal(new MaxDurationCheck(90.5));
	}

	[Test]
	public void The_short_forms_of_called_and_not_called_still_load() =>
		Checks("{called: es/search}, {not_called: delete}").Should().Equal(new CalledCheck("es/search"), new NotCalledCheck("delete"));

	[Test]
	[Arguments("{called: {input_contains: x}}", "needs a")]
	[Arguments("{called: {tool: a, input_contain: x}}", "has no key")]
	[Arguments("{called: {tool: a, input_matches: '('}}", "not a valid regular expression")]
	[Arguments("{called: {tool: a, input_contains: ''}}", "empty input_contains")]
	[Arguments("{not_called: {tool: a, input_matches: ''}}", "empty input_matches")]
	[Arguments("{called_before: {first: a}}", "needs a")]
	[Arguments("{called_before: a}", "must be a mapping")]
	[Arguments("{max_calls: -1}", "cannot be below 0")]
	[Arguments("{max_calls: {tool: a}}", "needs a count")]
	[Arguments("{max_tool_errors: -2}", "cannot be below 0")]
	[Arguments("{no_repeated_calls: false}", "remove the check")]
	[Arguments("{max_duration_seconds: 0}", "above zero")]
	[Arguments("{max_duration_seconds: soon}", "must be a number")]
	public void An_invalid_check_says_what_is_wrong(string check, string message) =>
		((Action)(() => Checks(check))).Should().Throw<FormatException>().WithMessage($"*{message}*");
}
