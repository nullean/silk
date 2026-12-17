using AwesomeAssertions;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class AxisReportTests
{
	private static TrialPoint P(string id, bool pass, int trial = 1, Usage? usage = null, string? triggers = null, string[]? activated = null) =>
		new(id, trial, pass, usage, triggers, activated);

	private static Usage U(int turns = 4, long input = 1000, long output = 200, double cost = 0.05) => new(input, output, 0, cost, turns, null);

	private static string[] Axes(IReadOnlyList<AxisImprovement> list) => [.. list.Select(a => a.Axis)];

	[Test]
	public void Nothing_to_compare_with_lists_nothing()
	{
		AxisReport.Improvements([P("a", true)], null).Should().BeEmpty();
	}

	[Test]
	public void A_run_equal_to_its_baseline_lists_nothing()
	{
		var run = new[] { P("a", true, usage: U(), triggers: "s", activated: ["s"]), P("b", false, usage: U(), triggers: "none", activated: []) };

		AxisReport.Improvements(run, run).Should().BeEmpty();
	}

	[Test]
	public void A_run_that_got_worse_lists_nothing()
	{
		var better = new[] { P("a", true, usage: U(2), triggers: "s", activated: ["s"]), P("b", true, usage: U(2)) };
		var worse = new[] { P("a", false, usage: U(8), triggers: "s", activated: []), P("b", false, usage: U(8)) };

		AxisReport.Improvements(worse, better).Should().BeEmpty();
	}

	[Test]
	public void Scenarios_that_now_pass_are_the_outcome_and_the_versions_axis_says_the_mean_rose()
	{
		var before = new[] { P("a", false), P("b", true), P("c", false) };
		var now = new[] { P("a", true), P("b", true), P("c", false) };

		var found = AxisReport.Improvements(now, before);

		Axes(found).Should().Equal("Outcome", "Drift");
		found[0].Group.Should().Be("Execution");
		found[0].Details.Should().ContainSingle().Which.Should().Be("a: 0/1 → 1/1 passed.");
		found[1].Headline.Should().Contain("33%").And.Contain("67%");
		found[1].Details[0].Should().Contain("1 better, 2 the same, 0 worse").And.Contain("Fewer than 5 pairs");
	}

	[Test]
	public void A_scenario_that_now_passes_every_trial_is_reliability_and_not_also_outcome()
	{
		var before = new[] { P("a", true, 1), P("a", false, 2), P("a", true, 3) };
		var now = new[] { P("a", true, 1), P("a", true, 2), P("a", true, 3) };

		var found = AxisReport.Improvements(now, before);

		Axes(found).Should().Equal("Reliability", "Drift");
		found[0].Details.Should().ContainSingle().Which.Should().Be("a: 2/3 → 3/3 trials passed.");
	}

	[Test]
	public void Passing_more_trials_but_not_all_of_them_is_the_outcome_and_not_reliability()
	{
		var before = new[] { P("a", true, 1), P("a", false, 2), P("a", false, 3) };
		var now = new[] { P("a", true, 1), P("a", true, 2), P("a", false, 3) };

		var found = AxisReport.Improvements(now, before);

		Axes(found).Should().Equal("Outcome", "Drift");
		found[0].Details.Should().ContainSingle().Which.Should().Be("a: 1/3 → 2/3 passed.");
	}

	[Test]
	public void A_single_trial_says_nothing_about_reliability()
	{
		AxisReport.Improvements([P("a", true)], [P("a", false)]).Select(a => a.Axis).Should().NotContain("Reliability");
	}

	[Test]
	public void A_higher_trigger_rate_or_a_lower_false_trigger_rate_is_selection_and_activation()
	{
		var before = new[] { P("a", true, triggers: "s", activated: []), P("b", true, triggers: "none", activated: ["s"]) };
		var now = new[] { P("a", true, triggers: "s", activated: ["s"]), P("b", true, triggers: "none", activated: []) };

		var found = AxisReport.Improvements(now, before);

		Axes(found).Should().Equal("Trigger");
		found[0].Group.Should().Be("Discovery");
		found[0].Details.Should().Equal("Trigger rate 0% → 100% (0/1 → 1/1).", "False-trigger rate 100% → 0% (1/1 → 0/1).");
	}

	[Test]
	public void A_baseline_that_lost_its_transcripts_says_nothing_about_activation()
	{
		var before = new[] { P("a", true, triggers: "s", activated: null) };
		var now = new[] { P("a", true, triggers: "s", activated: ["s"]) };

		AxisReport.Improvements(now, before).Should().BeEmpty();
	}

	[Test]
	public void A_fall_in_cost_of_ten_percent_or_more_counts_and_a_smaller_one_is_noise()
	{
		var before = new[] { P("a", true, usage: U(10, 1000, 1000, 1.00)) };

		var found = AxisReport.Improvements([P("a", true, usage: U(9, 900, 1000, 0.95))], before);
		Axes(found).Should().Equal("Cost");
		found[0].Details.Should().Equal("Turns per trial 10 → 9 (-10%).");

		// 5% fewer turns, 2.5% fewer tokens, 4% cheaper: all inside the noise
		AxisReport.Improvements([P("a", true, usage: U(19, 975, 1000, 0.96))], [P("a", true, usage: U(20, 1000, 1000, 1.00))]).Should().BeEmpty();
	}

	[Test]
	public void Cost_counts_only_scenarios_both_runs_have_and_never_a_missing_figure()
	{
		var before = new[] { P("a", true, usage: U(10)), P("only-before", true, usage: U(1)) };
		var now = new[] { P("a", true, usage: U(10)), P("only-now", true, usage: U(1)), P("a", true, 2, usage: null) };

		AxisReport.Improvements(now, before).Should().BeEmpty();
		AxisReport.Improvements([P("a", true, usage: null)], before).Should().BeEmpty();
	}

	[Test]
	public void Uplift_is_the_first_arm_against_the_second_and_only_when_the_first_is_better()
	{
		var with = new[] { P("a", true), P("b", true) };
		var without = new[] { P("a", false), P("b", true) };

		var found = AxisReport.Improvements(with, null, without, "without-skill", "with-skill");

		Axes(found).Should().Equal("Uplift");
		found[0].Group.Should().Be("Value");
		found[0].Headline.Should().Be("with-skill passes 100% of its scenarios, without-skill 50%.");

		AxisReport.Improvements(without, null, with, "with-skill", "without-skill").Should().BeEmpty();
		AxisReport.Improvements(with, null, with, "x", "y").Should().BeEmpty();
	}

	[Test]
	public void Axes_come_in_the_order_the_docs_list_them()
	{
		var before = new[] { P("a", false, usage: U(10), triggers: "s", activated: []) };
		var now = new[] { P("a", true, usage: U(5), triggers: "s", activated: ["s"]) };

		Axes(AxisReport.Improvements(now, before, [P("a", false)], "off", "on")).Should().Equal("Trigger", "Outcome", "Uplift", "Cost", "Drift");
	}
}
