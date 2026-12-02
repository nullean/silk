using AwesomeAssertions;
using Nullean.Silk.Agents.ClaudeCode;

namespace Nullean.Silk.Tests;

public class ClaudeStreamParserTests
{
	[Test]
	public void A_real_run_gives_its_tool_calls_with_server_name_and_result()
	{
		var transcript = ClaudeStreamParser.Parse(Samples.Fixture("claude/shout.stream.jsonl"), 0, "");

		transcript.RunFailed.Should().BeFalse();
		transcript.ToolCalls.Select(c => c.Qualified).Should().Equal("ToolSearch", "echo/shout");
		var shout = transcript.ToolCalls[1];
		shout.Server.Should().Be("echo");
		shout.Name.Should().Be("shout");
		shout.Input!["text"]!.GetValue<string>().Should().Be("silk");
		shout.Result.Should().Be("SILK");
		shout.IsError.Should().BeFalse();
		transcript.FinalAnswer.Should().Be("The shout tool returned exactly: `SILK`");
		transcript.McpErrors.Should().BeEmpty();
	}

	[Test]
	public void A_real_run_reports_usage()
	{
		var usage = ClaudeStreamParser.Parse(Samples.Fixture("claude/shout.stream.jsonl"), 0, "").Usage;

		usage.Should().NotBeNull();
		usage.Turns.Should().Be(3);
		usage.InputTokens.Should().Be(8);
		usage.OutputTokens.Should().Be(132);
		usage.CachedTokens.Should().Be(70542);
		usage.CostUsd.Should().BeApproximately(0.0754, 0.0001);
		usage.Duration.Should().Be(TimeSpan.FromMilliseconds(2960));
	}

	[Test]
	public void An_mcp_server_the_init_event_calls_failed_is_reported_even_though_the_run_succeeds()
	{
		var transcript = ClaudeStreamParser.Parse(Samples.Fixture("claude/mcp-failed.stream.jsonl"), 0, "");

		transcript.RunFailed.Should().BeFalse("the real CLI exits 0 and is_error is false; only the init event knows");
		transcript.McpErrors.Should().Equal("broken");
	}

	[Test]
	public void Output_with_no_result_message_is_a_failed_run_naming_the_exit_code_and_stderr()
	{
		var transcript = ClaudeStreamParser.Parse("{\"type\":\"system\",\"subtype\":\"init\"}\n", 7, "boom");

		transcript.RunFailed.Should().BeTrue();
		transcript.FailureReason.Should().Contain("exit 7").And.Contain("boom");
	}

	[Test]
	public void A_result_with_is_error_is_a_failed_run_that_keeps_the_tool_calls_seen_so_far()
	{
		const string stream =
			"""
			{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{}}]}}
			{"type":"result","is_error":true,"result":"limit"}
			""";

		var transcript = ClaudeStreamParser.Parse(stream, 1, "");

		transcript.RunFailed.Should().BeTrue();
		transcript.ToolCalls.Should().ContainSingle().Which.Name.Should().Be("Bash");
	}

	[Test]
	public void A_stray_non_json_line_is_skipped()
	{
		var stream = "warning: something\n" + Samples.Fixture("claude/shout.stream.jsonl");

		ClaudeStreamParser.Parse(stream, 0, "").ToolCalls.Should().HaveCount(2);
	}

	[Test]
	public void A_tool_call_with_no_result_has_no_error_flag()
	{
		const string stream =
			"""
			{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"mcp__s__t","input":{}}]}}
			{"type":"result","is_error":false,"result":"done"}
			""";

		var call = ClaudeStreamParser.Parse(stream, 0, "").ToolCalls.Single();

		call.IsError.Should().BeNull();
		call.Result.Should().BeNull();
	}

	[Test]
	public void A_tool_result_flagged_as_an_error_marks_the_call_as_errored_and_keeps_its_text()
	{
		const string stream =
			"""
			{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"mcp__s__t","input":{}}]}}
			{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","is_error":true,"content":"index_not_found"}]}}
			{"type":"result","is_error":false,"result":"done"}
			""";

		var call = ClaudeStreamParser.Parse(stream, 0, "").ToolCalls.Single();

		call.IsError.Should().BeTrue();
		call.Result.Should().Be("index_not_found");
	}

	[Test]
	[Arguments("mcp__echo__shout", "echo", "shout")]
	[Arguments("mcp__a__b__c", "a", "b__c")]
	[Arguments("mcp__x", null, "mcp__x")]
	[Arguments("mcp____t", null, "mcp____t")]
	[Arguments("mcp__s__", null, "mcp__s__")]
	[Arguments("Bash", null, "Bash")]
	public void Tool_names_split_into_server_and_tool(string name, string? server, string tool) =>
		ClaudeStreamParser.SplitName(name).Should().Be((server, tool));
}
