using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Checking;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Running;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>
/// Cost and turns for Codex and Cursor. Neither reports a dollar figure, so it is estimated from a price table pinned in source and
/// labelled as an estimate. The streams are real captures (Fixtures/README.md); the expected figures are worked out by hand from the
/// token counts in them, so the test does not repeat the code's own arithmetic.
/// </summary>
public class CostParityTests
{
	private static string Fixture(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", path));

	// ----- the price table

	[Test]
	[Arguments("gpt-5.6-sol", 5.0, 0.5, 30.0)]
	[Arguments("GPT-5.6-Terra", 2.0, 0.2, 12.0)]
	[Arguments("openai/gpt-5.6-luna", 0.2, 0.02, 1.2)]
	[Arguments("gpt-5.6-sol[reasoning=medium]", 5.0, 0.5, 30.0)]
	public void The_table_knows_the_models_it_was_read_for(string model, double input, double cached, double output) =>
		ModelPrices.Find(model).Should().Be(new ModelPrice(input, cached, output));

	[Test]
	[Arguments(null)]
	[Arguments("")]
	[Arguments("Auto")]
	[Arguments("gpt-5.6-sol-fast")]
	[Arguments("GPT-5.6 Sol 272K Medium")]
	public void A_model_without_an_entry_has_no_price_and_so_no_estimate(string? model)
	{
		ModelPrices.Find(model).Should().BeNull();
		ModelPrices.Estimate(model, 1000, 1000, 1000).Should().BeNull();
	}

	[Test]
	public void An_estimate_prices_input_cached_input_and_output_apart()
	{
		// 100k uncached at $5 + 100k cached at $0.50 + 100k out at $30, per million: 0.5 + 0.05 + 3
		ModelPrices.Estimate("gpt-5.6-sol", 100_000, 100_000, 100_000).Should().BeApproximately(3.55, 1e-9);
	}

	[Test]
	public void A_cache_write_costs_one_and_a_quarter_times_the_input_rate()
	{
		ModelPrices.Estimate("gpt-5.6-sol", 0, 0, 0, cacheWrite: 100_000).Should().BeApproximately(0.625, 1e-9);
	}

	[Test]
	public void A_prompt_over_272k_tokens_is_billed_at_double_input_and_one_and_a_half_times_output()
	{
		// 272,001 input tokens in all: 2 x $5 x 0.272001 = 2.72001 ; 1M out at 1.5 x $30 = 45
		ModelPrices.Estimate("gpt-5.6-sol", 272_001, 0, 1_000_000).Should().BeApproximately(47.72001, 1e-9);
		// exactly 272,000 is not over the line
		ModelPrices.Estimate("gpt-5.6-sol", 272_000, 0, 0).Should().BeApproximately(1.36, 1e-9);
	}

	[Test]
	public void Cache_writes_count_toward_the_long_prompt_line_too()
	{
		// 100,000 + 100,000 + 72,001 = 272,001 in all, over the line only because of the write
		ModelPrices
			.Estimate("gpt-5.6-sol", 100_000, 100_000, 0, cacheWrite: 72_001)
			.Should()
			.BeApproximately(2.0 * ((100_000 * 5.0) + (100_000 * 0.5) + (72_001 * 5.0 * 1.25)) / 1_000_000, 1e-9);
	}

	[Test]
	public void The_cached_tokens_count_toward_the_long_prompt_line()
	{
		ModelPrices.Estimate("gpt-5.6-sol", 1_000, 272_000, 0).Should().BeApproximately(2.0 * ((1_000 * 5.0) + (272_000 * 0.5)) / 1_000_000, 1e-9);
	}

	// ----- Codex

	[Test]
	public void Codex_with_a_priced_model_gets_an_estimated_cost_worked_from_its_tokens()
	{
		// the stream: 57189 input (49152 of them cached), 299 out. Uncached 8037 x $5 + 49152 x $0.5 + 299 x $30, per million
		var t = CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "", "gpt-5.6-sol");

		t.Usage!.InputTokens.Should().Be(8037);
		t.Usage.CachedTokens.Should().Be(49152);
		t.Usage.OutputTokens.Should().Be(299);
		t.Usage.CostUsd.Should().BeApproximately(0.073731, 1e-9);
		t.Usage.CostEstimated.Should().BeTrue();
		t.Usage.Model.Should().Be("gpt-5.6-sol");
	}

	[Test]
	public void Codex_with_no_model_or_an_unpriced_one_has_tokens_but_no_cost_and_nothing_marked_estimated()
	{
		foreach (var model in new string?[] { null, "gpt-unknown" })
		{
			var t = CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "", model);

			t.Usage!.CostUsd.Should().BeNull();
			t.Usage.CostEstimated.Should().BeFalse();
			t.Usage.Model.Should().BeNull();
			t.Usage.OutputTokens.Should().Be(299);
		}
	}

	[Test]
	public void Codex_turns_are_its_tool_calls_plus_the_closing_answer()
	{
		CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "").Usage!.Turns.Should().Be(1, "no tool call: one answer");
		var shout = CodexStreamParser.Parse(Fixture("codex/shout.stream.jsonl"), 0, "");
		shout.ToolCalls.Should().ContainSingle();
		shout.Usage!.Turns.Should().Be(2, "one tool call, then the answer");
		var shell = CodexStreamParser.Parse(Fixture("codex/shell-and-file.stream.jsonl"), 0, "");
		shell.Usage!.Turns.Should().Be(shell.ToolCalls.Count + 1);
	}

	[Test]
	public void Codex_duration_is_the_wall_clock_silk_measured_and_absent_when_not_given()
	{
		CodexStreamParser.Parse(Fixture("codex/shout.stream.jsonl"), 0, "", wallClock: TimeSpan.FromSeconds(7)).Usage!
			.Duration
			.Should()
			.Be(TimeSpan.FromSeconds(7));
		CodexStreamParser.Parse(Fixture("codex/shout.stream.jsonl"), 0, "").Usage!.Duration.Should().BeNull();
	}

	[Test]
	public void A_codex_run_of_two_turns_adds_the_cost_of_both()
	{
		// the capture's one turn.completed line, repeated: the same tokens twice
		var raw = Fixture("codex/priced-model.stream.jsonl");
		var done = raw.Split('\n').Single(l => l.Contains("turn.completed", StringComparison.Ordinal));
		var twice = raw.Replace(done, done + "\n" + done, StringComparison.Ordinal);

		var t = CodexStreamParser.Parse(twice, 0, "", "gpt-5.6-sol");

		t.Usage!.CostUsd.Should().BeApproximately(2 * 0.073731, 1e-9);
		t.Usage.OutputTokens.Should().Be(2 * 299);
	}

	// ----- Cursor

	[Test]
	public void Cursor_with_a_priced_model_gets_an_estimated_cost_including_cache_writes()
	{
		// the stream: 9 in, 27900 cache read, 15298 cache write, 125 out
		// (9 x 5 + 27900 x 0.5 + 15298 x 5 x 1.25 + 125 x 30) per million
		var t = CursorStreamParser.Parse(Fixture("cursor/priced-model.stream.jsonl"), 0, "", model: "gpt-5.6-sol");

		t.Usage!.CostUsd.Should().BeApproximately(0.1133575, 1e-9);
		t.Usage.CostEstimated.Should().BeTrue();
		t.Usage.Model.Should().Be("gpt-5.6-sol");
	}

	[Test]
	public void Cursors_own_name_for_its_model_has_no_price_so_there_is_no_estimate()
	{
		// the init event says "GPT-5.6 Sol 272K Medium": a display name, not an id silk can price
		var t = CursorStreamParser.Parse(Fixture("cursor/priced-model.stream.jsonl"), 0, "");

		t.Usage!.CostUsd.Should().BeNull();
		t.Usage.CostEstimated.Should().BeFalse();
		var auto = CursorStreamParser.Parse(Fixture("cursor/shout.stream.jsonl"), 0, "");
		auto.Usage!.CostUsd.Should().BeNull("'Auto' is not one model");
	}

	[Test]
	public void Cursor_turns_are_the_distinct_model_calls_it_tagged()
	{
		CursorStreamParser.Parse(Fixture("cursor/priced-model.stream.jsonl"), 0, "").Usage!.Turns.Should().Be(2);
		CursorStreamParser.Parse(Fixture("cursor/shout.stream.jsonl"), 0, "").Usage!.Turns.Should().Be(2);
		CursorStreamParser.Parse(Fixture("cursor/shell-failed.stream.jsonl"), 0, "").Usage!.Turns.Should().Be(1);
	}

	[Test]
	public void A_cursor_stream_that_tags_no_model_call_reports_no_turn_count_rather_than_zero()
	{
		var raw = System.Text.RegularExpressions.Regex.Replace(Fixture("cursor/priced-model.stream.jsonl"), "\"model_call_id\":\"[^\"]*\",?", "");

		CursorStreamParser.Parse(raw, 0, "").Usage!.Turns.Should().BeNull();
	}

	[Test]
	public void The_model_in_the_init_event_is_used_when_the_run_names_none_and_it_is_priced()
	{
		// the capture's init event said "GPT-5.6 Sol 272K Medium"; a stream whose init event says an id silk can price is priced without being told
		var raw = Fixture("cursor/priced-model.stream.jsonl").Replace("GPT-5.6 Sol 272K Medium", "gpt-5.6-sol", StringComparison.Ordinal);

		var t = CursorStreamParser.Parse(raw, 0, "");

		t.Usage!.CostUsd.Should().BeApproximately(0.1133575, 1e-9);
		t.Usage.Model.Should().Be("gpt-5.6-sol");
		CursorStreamParser.Parse(raw, 0, "", model: "gpt-5.6-terra").Usage!.Model.Should().Be("gpt-5.6-terra", "the model the run asked for wins");
	}

	[Test]
	public void Cursor_duration_is_what_the_result_event_reports() =>
		CursorStreamParser.Parse(Fixture("cursor/priced-model.stream.jsonl"), 0, "").Usage!.Duration.Should().Be(TimeSpan.FromMilliseconds(5438));

	// ----- the checks now run for them

	[Test]
	public void A_turn_cap_is_now_checked_for_codex_and_cursor_and_fails_when_over()
	{
		var codex = CodexStreamParser.Parse(Fixture("codex/shout.stream.jsonl"), 0, "");
		var cursor = CursorStreamParser.Parse(Fixture("cursor/priced-model.stream.jsonl"), 0, "");

		StructuralCheck.Violations(Scenario([new MaxTurnsCheck(2)]), codex).Should().BeEmpty();
		StructuralCheck.Violations(Scenario([new MaxTurnsCheck(1)]), codex).Should().ContainSingle().Which.Should().Contain("2 turns");
		StructuralCheck.Violations(Scenario([new MaxTurnsCheck(1)]), cursor).Should().ContainSingle();
	}

	[Test]
	public void A_cost_cap_on_an_estimated_cost_says_so_and_one_with_no_price_fails_saying_how_to_fix_it()
	{
		var priced = CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "", "gpt-5.6-sol");
		var unpriced = CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "");

		StructuralCheck.Violations(Scenario([new MaxCostCheck(0.10)]), priced).Should().BeEmpty();
		StructuralCheck
			.Violations(Scenario([new MaxCostCheck(0.05)]), priced)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("(estimated)")
			.And
			.Contain("$0.0737");
		StructuralCheck
			.Violations(Scenario([new MaxCostCheck(1)]), unpriced)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("--agent-model")
			.And
			.Contain("gpt-5.6-sol");
	}

	// ----- where the figure shows

	[Test]
	public void An_estimated_cost_is_labelled_in_the_report_and_an_agents_own_is_not()
	{
		var estimated = CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "", "gpt-5.6-sol");
		var reported = Run([], new Usage(1, 2, null, 0.5, 1, null));

		string Out(Transcript t) =>
			JUnitReport.Render([new JUnitSuite("s", "codex", null, [new ScenarioResult("a", "p", t, new Verdict(true, "ok", []), [], 1)])]);

		Out(estimated).Should().Contain("$0.0737 (estimated)");
		Out(reported).Should().Contain("$0.5000").And.NotContain("estimated");
	}

	[Test]
	public void The_model_and_the_estimated_flag_survive_a_stored_transcript()
	{
		var original = CodexStreamParser.Parse(Fixture("codex/priced-model.stream.jsonl"), 0, "", "gpt-5.6-sol");

		var back = TranscriptJson.FromJson(JsonNode.Parse(TranscriptJson.ToJson(original).ToJsonString()));

		back.Usage.Should().Be(original.Usage);
		back.Usage!.CostEstimated.Should().BeTrue();
	}
}
