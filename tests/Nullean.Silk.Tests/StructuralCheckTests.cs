using AwesomeAssertions;
using Nullean.Silk.Checking;
using Nullean.Silk.Model;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class StructuralCheckTests
{
	[Test]
	public void A_required_tool_that_was_never_called_is_a_violation_even_with_no_calls_at_all() =>
		StructuralCheck
			.Violations(Scenario([new CalledCheck("echo/shout")]), Run([]))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("never called required tool 'echo/shout'");

	[Test]
	public void A_required_tool_that_was_called_is_not_a_violation() =>
		StructuralCheck.Violations(Scenario([new CalledCheck("echo/shout")]), Run([Call("shout", "echo")])).Should().BeEmpty();

	[Test]
	public void A_bare_tool_name_matches_that_tool_on_any_server() =>
		StructuralCheck.Violations(Scenario([new CalledCheck("shout")]), Run([Call("shout", "other")])).Should().BeEmpty();

	[Test]
	public void A_qualified_name_does_not_match_the_same_tool_on_another_server() =>
		StructuralCheck.Violations(Scenario([new CalledCheck("echo/shout")]), Run([Call("shout", "other")])).Should().ContainSingle();

	[Test]
	public void A_forbidden_tool_that_was_called_is_a_violation() =>
		StructuralCheck
			.Violations(Scenario([new NotCalledCheck("delete")]), Run([Call("delete", "es")]))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("called forbidden tool 'delete'");

	[Test]
	public void A_forbidden_tool_that_was_not_called_is_not_a_violation() =>
		StructuralCheck.Violations(Scenario([new NotCalledCheck("delete")]), Run([Call("search", "es")])).Should().BeEmpty();

	[Test]
	public void Too_many_turns_is_a_violation() =>
		StructuralCheck
			.Violations(Scenario([new MaxTurnsCheck(3)]), Run([], new Usage(null, null, null, null, 4, null)))
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("4 turns");

	[Test]
	public void Turns_within_budget_are_not_a_violation() =>
		StructuralCheck.Violations(Scenario([new MaxTurnsCheck(3)]), Run([], new Usage(null, null, null, null, 3, null))).Should().BeEmpty();

	[Test]
	public void A_turn_budget_cannot_pass_when_the_agent_did_not_report_turns() =>
		StructuralCheck.Violations(Scenario([new MaxTurnsCheck(3)]), Run([])).Should().ContainSingle().Which.Should().Contain("did not report");

	[Test]
	public void An_mcp_server_that_did_not_connect_is_a_violation_even_with_no_checks() =>
		StructuralCheck.Violations(Scenario(), Run([], mcpErrors: ["broken"])).Should().ContainSingle().Which.Should().Contain("'broken' did not connect");

	[Test]
	public void Every_violation_is_reported_not_just_the_first() =>
		StructuralCheck.Violations(Scenario([new CalledCheck("a"), new NotCalledCheck("b")]), Run([Call("b")])).Should().HaveCount(2);
}
