using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Judging;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class JudgeFormatTests
{
	[Test]
	public void A_pass_verdict_parses() => JudgeFormat.ParseVerdict("""{"verdict":"pass","reasons":"did it"}""").Should().Be(new Verdict(true, "did it"));

	[Test]
	public void A_fail_verdict_parses() => JudgeFormat.ParseVerdict("""{"verdict":"fail","reasons":"did not"}""").Should().Be(new Verdict(false, "did not"));

	[Test]
	public void The_verdict_word_is_case_insensitive() => JudgeFormat.ParseVerdict("""{"verdict":"PASS","reasons":"x"}""").Pass.Should().BeTrue();

	[Test]
	public void A_verdict_in_a_markdown_fence_parses() =>
		JudgeFormat.ParseVerdict("```json\n{\"verdict\":\"pass\",\"reasons\":\"x\"}\n```").Pass.Should().BeTrue();

	[Test]
	[Arguments("not json at all")]
	[Arguments("")]
	[Arguments("""{"verdict":"maybe","reasons":"x"}""")]
	[Arguments("""{"verdict":true,"reasons":"x"}""")]
	[Arguments("""{"reasons":"no verdict"}""")]
	public void Anything_that_is_not_a_clear_pass_is_a_fail_never_a_pass(string answer) => JudgeFormat.ParseVerdict(answer).Pass.Should().BeFalse();

	[Test]
	public void A_verdict_that_is_not_json_says_so_and_quotes_it() =>
		JudgeFormat.ParseVerdict("garbled").Reasons.Should().Contain("not the expected JSON").And.Contain("garbled");

	[Test]
	public void The_prompt_has_the_task_the_calls_the_answer_and_the_criteria()
	{
		var transcript = Run([Call("shout", "echo") with { Input = JsonNode.Parse("""{"text":"silk"}""") }]);

		var prompt = JudgeFormat.BuildPrompt("the task", "the criteria", transcript);

		prompt.Should().Contain("the task").And.Contain("the criteria").And.Contain("the answer").And.Contain("""- echo/shout({"text":"silk"}) -> ok""");
	}

	[Test]
	public void The_prompt_says_when_there_were_no_calls_or_no_answer()
	{
		var prompt = JudgeFormat.BuildPrompt("t", "c", Transcript.Failed("boom"));

		prompt.Should().Contain("(none)").And.Contain("did not complete normally");
	}

	[Test]
	public void The_cli_judge_reads_the_verdict_out_of_the_json_envelope() =>
		ClaudeCliJudge
			.ParseEnvelope("""{"type":"result","result":"{\"verdict\":\"pass\",\"reasons\":\"fine\"}"}""", true, "")
			.Should()
			.Be(new Verdict(true, "fine"));

	[Test]
	public void The_cli_judge_fails_when_the_process_did_not_exit() =>
		ClaudeCliJudge.ParseEnvelope("", false, "slow").Should().Match<Verdict>(v => !v.Pass && v.Reasons.Contains("did not exit"));

	[Test]
	public void The_cli_judge_fails_when_the_envelope_is_not_json() => ClaudeCliJudge.ParseEnvelope("oops", true, "").Pass.Should().BeFalse();
}
