using AwesomeAssertions;
using Nullean.Silk.Agents.Codex;

namespace Nullean.Silk.Tests;

public class CodexStreamParserTests
{
	private static Nullean.Silk.Transcripts.Transcript Parse(string fixture, string stderr = "", int exit = 0) =>
		CodexStreamParser.Parse(Samples.Fixture("codex/" + fixture), exit, stderr);

	[Test]
	public void An_mcp_call_gives_its_server_tool_input_and_the_result_as_the_agent_saw_it()
	{
		var t = Parse("shout.stream.jsonl");

		t.RunFailed.Should().BeFalse(t.FailureReason);
		t.ToolCalls.Select(c => c.Qualified).Should().Equal("echo/shout");
		var call = t.ToolCalls[0];
		call.Server.Should().Be("echo");
		call.Input!["text"]!.GetValue<string>().Should().Be("silk");
		call.Result.Should().Be("""{"content":[{"type":"text","text":"SILK"}]}""");
		call.IsError.Should().BeFalse();
		t.FinalAnswer.Should().Contain("SILK");
	}

	[Test]
	public void Cached_tokens_are_taken_out_of_the_input_count_turns_are_counted_and_no_cost_is_invented_without_a_model()
	{
		var usage = Parse("shout.stream.jsonl").Usage;

		usage.Should().NotBeNull();
		usage.InputTokens.Should().Be(59914 - 39552);
		usage.CachedTokens.Should().Be(39552);
		usage.OutputTokens.Should().Be(120);
		usage.Turns.Should().Be(2, "one tool call, then the answer");
		usage.CostUsd.Should().BeNull("no model was named, so there is no price");
	}

	[Test]
	public void A_cancelled_mcp_call_is_an_error_and_its_result_is_the_error_message()
	{
		var call = Parse("mcp-cancelled.stream.jsonl").ToolCalls.Single();

		call.IsError.Should().BeTrue();
		call.Result.Should().Be("user cancelled MCP tool call");
	}

	[Test]
	public void Shell_and_file_items_are_tool_calls_and_a_rejected_one_is_an_error()
	{
		var t = Parse("tools-rejected.stream.jsonl");

		t.ToolCalls.Select(c => c.Name).Should().Equal("command_execution", "file_change");
		t.ToolCalls.Should().OnlyContain(c => c.IsError == true && c.Server == null);
		t.ToolCalls[0].Input!["command"]!.GetValue<string>().Should().Contain("cat hello.txt");
	}

	[Test]
	public void A_command_that_exits_non_zero_is_an_error_and_its_output_is_the_result()
	{
		var call = Parse("command-failed.stream.jsonl").ToolCalls.Single();

		call.IsError.Should().BeTrue();
		call.Result.Should().Contain("No such file or directory");
	}

	[Test]
	public void A_command_that_succeeds_is_not_an_error_and_its_output_is_the_result()
	{
		var t = Parse("shell-and-file.stream.jsonl");

		t.ToolCalls.Select(c => c.Name).Should().Equal("command_execution");
		t.ToolCalls[0].IsError.Should().BeFalse();
		t.ToolCalls[0].Result.Should().Be("hi\n");
	}

	[Test]
	public void The_last_agent_message_is_the_final_answer_and_is_not_a_tool_call()
	{
		var t = Parse("tools-rejected.stream.jsonl");

		t.FinalAnswer.Should().StartWith("The tool approval process failed");
		t.ToolCalls.Should().NotContain(c => c.Name == "agent_message");
	}

	[Test]
	public void Error_items_are_warnings_not_failures()
	{
		var t = Parse("mcp-broken.stream.jsonl");

		t.RunFailed.Should().BeFalse();
		t.Warnings.Should().ContainSingle().Which.Should().Contain("approval_policy");
	}

	[Test]
	public void A_failed_turn_fails_the_run_with_the_agents_message()
	{
		var t = Parse("turn-failed.stream.jsonl", exit: 1);

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("not-a-real-model");
		t.Usage.Should().BeNull();
	}

	[Test]
	public void A_server_that_failed_to_start_is_only_in_stderr_and_is_reported_once()
	{
		var t = Parse("mcp-broken.stream.jsonl", Samples.Fixture("codex/mcp-broken.stderr.txt"));

		t.McpErrors.Should().Equal("broken");
		Parse("mcp-broken.stream.jsonl").McpErrors.Should().BeEmpty();
	}

	[Test]
	public void Output_without_a_completed_turn_is_a_failed_run_not_a_silent_pass()
	{
		var t = CodexStreamParser.Parse("not json\n{\"type\":\"thread.started\"}\n", 0, "boom");

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("no turn.completed").And.Contain("boom");
	}
}
