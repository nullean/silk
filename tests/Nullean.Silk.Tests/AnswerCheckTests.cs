using AwesomeAssertions;
using Nullean.Silk.Checking;
using Nullean.Silk.Model;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class AnswerCheckTests
{
	private static Transcript Answering(string? answer) => new("raw", [], answer, false, null);

	private static IReadOnlyList<string> Violations(Check check, string? answer) => StructuralCheck.Violations(Scenario([check]), Answering(answer));

	[Test]
	public void Contains_passes_when_the_text_is_in_the_answer() =>
		Violations(new AnswerContainsCheck("elastic kb cases"), "run elastic kb cases now").Should().BeEmpty();

	[Test]
	public void Contains_fails_when_the_text_is_missing() =>
		Violations(new AnswerContainsCheck("observability"), "security only")
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("does not contain 'observability'");

	[Test]
	public void Contains_is_case_sensitive_by_default() => Violations(new AnswerContainsCheck("Security"), "security").Should().ContainSingle();

	[Test]
	public void Contains_can_ignore_case() => Violations(new AnswerContainsCheck("Security", CaseSensitive: false), "in SECURITY").Should().BeEmpty();

	[Test]
	public void ContainsAny_passes_on_one_match_and_fails_on_none()
	{
		var check = new AnswerContainsAnyCheck(["_find", "get-cases-find"]);
		Violations(check, "GET /api/cases/_find").Should().BeEmpty();
		Violations(check, "GET /api/cases").Should().ContainSingle().Which.Should().Contain("none of '_find', 'get-cases-find'");
	}

	[Test]
	public void ContainsAny_can_ignore_case() => Violations(new AnswerContainsAnyCheck(["MCP"], CaseSensitive: false), "set up mcp").Should().BeEmpty();

	[Test]
	public void Matches_uses_a_regular_expression_anywhere_in_the_answer()
	{
		Violations(new AnswerMatchesCheck(@"case-\d+"), "closed case-42 today").Should().BeEmpty();
		Violations(new AnswerMatchesCheck(@"case-\d+"), "closed case-x today").Should().ContainSingle().Which.Should().Contain("does not match");
	}

	[Test]
	public void Matches_can_ignore_case() => Violations(new AnswerMatchesCheck("^FROM logs", CaseSensitive: false), "from logs | limit 1").Should().BeEmpty();

	[Test]
	public void A_pathological_pattern_fails_instead_of_hanging()
	{
		var answer = new string('a', 60) + "!";
		Violations(new AnswerMatchesCheck("^(a+)+$"), answer).Should().ContainSingle();
	}

	[Test]
	public void Length_enforces_both_bounds()
	{
		var check = new AnswerLengthCheck(5, 10);
		Violations(check, "12345").Should().BeEmpty();
		Violations(check, "1234567890").Should().BeEmpty();
		Violations(check, "1234").Should().ContainSingle().Which.Should().Contain("fewer than the required 5");
		Violations(check, "12345678901").Should().ContainSingle().Which.Should().Contain("more than the allowed 10");
	}

	[Test]
	public void Length_with_only_one_bound_ignores_the_other()
	{
		Violations(new AnswerLengthCheck(3, null), new string('x', 5000)).Should().BeEmpty();
		Violations(new AnswerLengthCheck(null, 3), "").Should().NotBeNull();
	}

	[Test]
	[Arguments(null)]
	[Arguments("")]
	public void No_final_answer_fails_every_answer_check_instead_of_passing_unchecked(string? answer)
	{
		Violations(new AnswerContainsCheck("x"), answer).Should().ContainSingle().Which.Should().Contain("no final answer");
		Violations(new AnswerContainsAnyCheck(["x"]), answer).Should().ContainSingle().Which.Should().Contain("no final answer");
		Violations(new AnswerMatchesCheck("x"), answer).Should().ContainSingle().Which.Should().Contain("no final answer");
		Violations(new AnswerLengthCheck(null, 10), answer).Should().ContainSingle().Which.Should().Contain("no final answer");
	}

	[Test]
	public void Every_violated_answer_check_is_reported_not_just_the_first() =>
		StructuralCheck.Violations(Scenario([new AnswerContainsCheck("a"), new AnswerContainsCheck("b")]), Answering("neither")).Should().HaveCount(2);
}

public class AnswerCheckLoaderTests
{
	private static IReadOnlyList<Check> Checks(string checks) =>
		SuiteLoader.Parse($"name: s\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c\n    checks:\n{checks}").Scenarios.Single().Checks;

	[Test]
	public void Short_forms_load()
	{
		var checks = Checks(
			"""
			      - answer_contains: elastic kb cases
			      - answer_contains_any: [_find, get-cases-find]
			      - answer_matches: 'case-\d+'
			      - answer_length: {min: 50, max: 4000}
			"""
		);
		checks.Should().HaveCount(4);
		checks[0].Should().Be(new AnswerContainsCheck("elastic kb cases"));
		((AnswerContainsAnyCheck)checks[1]).Values.Should().Equal("_find", "get-cases-find");
		((AnswerContainsAnyCheck)checks[1]).CaseSensitive.Should().BeTrue();
		checks[2].Should().Be(new AnswerMatchesCheck(@"case-\d+"));
		checks[3].Should().Be(new AnswerLengthCheck(50, 4000));
	}

	[Test]
	public void Long_forms_load_with_case_sensitivity()
	{
		var checks = Checks(
			"""
			      - answer_contains: {value: Security, case_sensitive: false}
			      - answer_contains_any: {values: [a, b], case_sensitive: false}
			      - answer_matches: {pattern: '^from', case_sensitive: false}
			"""
		);
		checks[0].Should().Be(new AnswerContainsCheck("Security", false));
		((AnswerContainsAnyCheck)checks[1]).CaseSensitive.Should().BeFalse();
		((AnswerContainsAnyCheck)checks[1]).Values.Should().Equal("a", "b");
		checks[2].Should().Be(new AnswerMatchesCheck("^from", false));
	}

	[Test]
	[Arguments("      - answer_contains: ''", "needs a non-empty text")]
	[Arguments("      - answer_contains_any: []", "needs a list of non-empty texts")]
	[Arguments("      - answer_matches: '(unclosed'", "not a valid regular expression")]
	[Arguments("      - answer_length: {}", "needs min and/or max")]
	[Arguments("      - answer_length: {min: 10, max: 5}", "min (10) is above max (5)")]
	[Arguments("      - answer_length: {min: -1}", "cannot be negative")]
	[Arguments("      - answer_length: {mini: 1}", "has no key 'mini'")]
	[Arguments("      - answer_contains: {value: x, case_sensitve: false}", "has no key 'case_sensitve'")]
	[Arguments("      - answer_contains: {value: x, case_sensitive: maybe}", "case_sensitive")]
	public void A_malformed_answer_check_is_a_format_error_that_says_what_is_wrong(string check, string message) =>
		((Action)(() => Checks(check))).Should().Throw<FormatException>().WithMessage($"*{message}*");
}
