using AwesomeAssertions;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class AxisReportTests
{
	private static TrialPoint P(string id, bool pass, int trial = 1, Usage? usage = null, string? triggers = null, string[]? activated = null) =>
		new(id, trial, pass, usage, triggers, activated);

	private static Usage U(int turns = 4, long input = 1000, long output = 200, double cost = 0.05) => new(input, output, 0, cost, turns, null);

	private static string Row(AxisStatus axis) =>
		string.Join("; ", axis.Rows.Select(r => $"{r.Name}: {r.Before} → {r.After}" + (r.Change.Length > 0 ? $" ({r.Change})" : "")));

	private static string[] Axes(IReadOnlyList<AxisStatus> list) => [.. list.Select(a => a.Axis)];

	[Test]
	public void Nothing_to_compare_with_lists_nothing()
	{
		AxisReport.Changes([P("a", true)], null).Should().BeEmpty();
	}

	[Test]
	public void A_run_equal_to_its_baseline_lists_nothing()
	{
		var run = new[] { P("a", true, usage: U(), triggers: "s", activated: ["s"]), P("b", false, usage: U(), triggers: "none", activated: []) };

		AxisReport.Changes(run, run).Should().BeEmpty();
	}

	[Test]
	public void A_run_that_got_worse_lists_what_got_worse_row_by_row()
	{
		var better = new[] { P("a", true, usage: U(2), triggers: "s", activated: ["s"]), P("b", true, usage: U(2)) };
		var worse = new[] { P("a", false, usage: U(8), triggers: "s", activated: []), P("b", false, usage: U(8)) };

		var found = AxisReport.Changes(worse, better);

		Axes(found).Should().Equal("Trigger", "Outcome", "Cost", "Drift");
		found.SelectMany(a => a.Rows).Should().OnlyContain(r => r.Direction == Direction.Worse);
		found.Single(a => a.Axis == "Outcome").Rows.Select(r => r.Name).Should().Equal("a", "b");
	}

	[Test]
	public void A_rise_in_cost_of_ten_percent_or_more_is_listed_as_worse_and_a_smaller_one_is_noise()
	{
		var before = new[] { P("a", true, usage: U(10, 4000, 1000, 1.00)) };

		var found = AxisReport.Changes([P("a", true, usage: U(12, 4900, 1100, 1.20))], before);

		Axes(found).Should().Equal("Cost");
		found[0]
			.Rows
			.Select(r => (r.Name, r.Direction, r.Change))
			.Should()
			.Equal(("Turns per trial", Direction.Worse, "+20%"), ("Tokens per trial", Direction.Worse, "+20%"), ("Cost per trial", Direction.Worse, "+20%"));
		AxisReport.Changes([P("a", true, usage: U(10, 4040, 1000, 1.04))], before).Should().BeEmpty();
	}

	[Test]
	public void A_cost_that_moved_by_a_large_share_of_a_small_figure_is_noise_below_the_absolute_floor()
	{
		// tokens and dollars triple, but by under 500 tokens and $0.002, and the turns are the same
		var before = new[] { P("a", true, usage: U(1, 100, 100, 0.001)) };

		AxisReport.Changes([P("a", true, usage: U(1, 300, 300, 0.002))], before).Should().BeEmpty();
		// the same share of larger figures is a finding, and a fall counts the same way
		var bigBefore = new[] { P("a", true, usage: U(4, 1000, 1000, 0.01)) };
		AxisReport.Changes([P("a", true, usage: U(8, 2000, 2000, 0.02))], bigBefore)[0].Rows.Should().OnlyContain(r => r.Direction == Direction.Worse);
		AxisReport.Changes([P("a", true, usage: U(2, 500, 500, 0.005))], bigBefore)[0].Rows.Should().OnlyContain(r => r.Direction == Direction.Better);
	}

	[Test]
	public void Scenarios_that_now_pass_are_the_outcome_and_the_versions_axis_says_the_mean_rose()
	{
		var before = new[] { P("a", false), P("b", true), P("c", false) };
		var now = new[] { P("a", true), P("b", true), P("c", false) };

		var found = AxisReport.Changes(now, before);

		Axes(found).Should().Equal("Outcome", "Drift");
		found[0].Group.Should().Be("Execution");
		Row(found[0]).Should().Be("a: 0/1 → 1/1 (+100 pts)");
		found[1].Headline.Should().Contain("33%").And.Contain("67%");
		found[1].Notes.Should().ContainSingle().Which.Should().Contain("1 better, 2 the same, 0 worse").And.Contain("p = ").And.Contain("Fewer than 5 pairs");
		found[1].Rows.Should().ContainSingle().Which.Notes.Should().Equal(1);
	}

	[Test]
	public void A_scenario_that_now_passes_every_trial_is_reliability_and_not_also_outcome()
	{
		var before = new[] { P("a", true, 1), P("a", false, 2), P("a", true, 3) };
		var now = new[] { P("a", true, 1), P("a", true, 2), P("a", true, 3) };

		var found = AxisReport.Changes(now, before);

		Axes(found).Should().Equal("Reliability", "Drift");
		Row(found[0]).Should().Be("a: 2/3 trials → 3/3 trials (+1 trials)");
	}

	[Test]
	public void Passing_more_trials_but_not_all_of_them_is_the_outcome_and_not_reliability()
	{
		var before = new[] { P("a", true, 1), P("a", false, 2), P("a", false, 3) };
		var now = new[] { P("a", true, 1), P("a", true, 2), P("a", false, 3) };

		var found = AxisReport.Changes(now, before);

		Axes(found).Should().Equal("Outcome", "Drift");
		Row(found[0]).Should().Be("a: 1/3 → 2/3 (+33 pts)");
	}

	[Test]
	public void A_single_trial_says_nothing_about_reliability()
	{
		AxisReport.Changes([P("a", true)], [P("a", false)]).Select(a => a.Axis).Should().NotContain("Reliability");
	}

	[Test]
	public void A_higher_trigger_rate_or_a_lower_false_trigger_rate_is_selection_and_activation()
	{
		var before = new[] { P("a", true, triggers: "s", activated: []), P("b", true, triggers: "none", activated: ["s"]) };
		var now = new[] { P("a", true, triggers: "s", activated: ["s"]), P("b", true, triggers: "none", activated: []) };

		var found = AxisReport.Changes(now, before);

		Axes(found).Should().Equal("Trigger");
		found[0].Group.Should().Be("Discovery");
		found[0]
			.Rows
			.Select(r => $"{r.Name}: {r.Before} → {r.After}")
			.Should()
			.Equal("Trigger rate: 0% (0/1) → 100% (1/1)", "False-trigger rate: 100% (1/1) → 0% (0/1)");
	}

	[Test]
	public void A_baseline_that_lost_its_transcripts_says_nothing_about_activation()
	{
		var before = new[] { P("a", true, triggers: "s", activated: null) };
		var now = new[] { P("a", true, triggers: "s", activated: ["s"]) };

		AxisReport.Changes(now, before).Should().BeEmpty();
	}

	[Test]
	public void A_fall_in_cost_of_ten_percent_or_more_counts_and_a_smaller_one_is_noise()
	{
		var before = new[] { P("a", true, usage: U(10, 1000, 1000, 1.00)) };

		var found = AxisReport.Changes([P("a", true, usage: U(9, 900, 1000, 0.95))], before);
		Axes(found).Should().Equal("Cost");
		Row(found[0]).Should().Be("Turns per trial: 10 → 9 (-10%)");

		// 5% fewer turns, 2.5% fewer tokens, 4% cheaper: all inside the noise
		AxisReport.Changes([P("a", true, usage: U(19, 975, 1000, 0.96))], [P("a", true, usage: U(20, 1000, 1000, 1.00))]).Should().BeEmpty();
	}

	[Test]
	public void Cost_counts_only_scenarios_both_runs_have_and_never_a_missing_figure()
	{
		var before = new[] { P("a", true, usage: U(10)), P("only-before", true, usage: U(1)) };
		var now = new[] { P("a", true, usage: U(10)), P("only-now", true, usage: U(1)), P("a", true, 2, usage: null) };

		AxisReport.Changes(now, before).Should().BeEmpty();
		AxisReport.Changes([P("a", true, usage: null)], before).Should().BeEmpty();
	}

	[Test]
	public void Uplift_is_the_first_arm_against_the_second_better_when_the_first_is_ahead_and_worse_when_it_is_behind()
	{
		var with = new[] { P("a", true), P("b", true) };
		var without = new[] { P("a", false), P("b", true) };

		var found = AxisReport.Changes(with, null, without, "without-skill", "with-skill");

		Axes(found).Should().Equal("Uplift");
		found[0].Group.Should().Be("Value");
		found[0].Headline.Should().Be("with-skill passes 100% of its scenarios, without-skill 50%.");

		var worse = AxisReport.Changes(without, null, with, "with-skill", "without-skill");
		Axes(worse).Should().Equal("Uplift");
		worse[0].Rows.Should().ContainSingle().Which.Direction.Should().Be(Direction.Worse);
		AxisReport.Changes(with, null, with, "x", "y").Should().BeEmpty();
	}

	[Test]
	public void Axes_come_in_the_order_the_docs_list_them()
	{
		var before = new[] { P("a", false, usage: U(10), triggers: "s", activated: []) };
		var now = new[] { P("a", true, usage: U(5), triggers: "s", activated: ["s"]) };

		Axes(AxisReport.Changes(now, before, [P("a", false)], "off", "on")).Should().Equal("Trigger", "Outcome", "Uplift", "Cost", "Drift");
	}

	[Test]
	public void Every_readable_axis_is_evaluated_whichever_way_it_moved()
	{
		var before = new[] { P("a", true, usage: U(2), triggers: "s", activated: ["s"]), P("b", true, usage: U(2)) };
		var worse = new[] { P("a", false, usage: U(8), triggers: "s", activated: []), P("b", false, usage: U(8)) };

		var found = AxisReport.Evaluate(worse, before);

		found
			.Select(a => (a.Axis, a.Direction))
			.Should()
			.Equal(("Trigger", Direction.Worse), ("Outcome", Direction.Worse), ("Cost", Direction.Worse), ("Drift", Direction.Worse));
	}

	[Test]
	public void A_run_equal_to_its_baseline_is_the_same_on_every_axis_it_could_read()
	{
		var run = new[] { P("a", true, usage: U(), triggers: "s", activated: ["s"]), P("b", false, usage: U(), triggers: "none", activated: []) };

		var found = AxisReport.Evaluate(run, run);

		found.Should().NotBeEmpty().And.OnlyContain(a => a.Direction == Direction.Same);
		found.Select(a => a.Headline).Should().OnlyContain(h => h == "No change.");
	}

	[Test]
	public void Some_scenarios_better_and_some_worse_is_mixed_and_the_artifact_keeps_both()
	{
		var before = new[] { P("up", false), P("down", true) };
		var now = new[] { P("up", true), P("down", false) };

		var outcome = AxisReport.Evaluate(now, before).Single(a => a.Axis == "Outcome");

		outcome.Direction.Should().Be(Direction.Mixed);
		outcome.Rows.Select(r => (r.Name, r.Direction)).Should().Equal(("up", Direction.Better), ("down", Direction.Worse));
		var moved = AxisReport.Changes(now, before).Single(a => a.Axis == "Outcome");
		moved.Rows.Select(r => r.Name).Should().Equal("up", "down");
	}

	[Test]
	public void A_scenario_that_passed_every_trial_and_no_longer_does_is_reliability_getting_worse()
	{
		var before = new[] { P("a", true, 1), P("a", true, 2) };
		var now = new[] { P("a", true, 1), P("a", false, 2) };

		AxisReport.Evaluate(now, before).Single(a => a.Axis == "Reliability").Direction.Should().Be(Direction.Worse);
	}

	[Test]
	public void An_axis_with_nothing_to_read_is_not_returned_at_all()
	{
		AxisReport.Evaluate([P("a", true)], null).Should().BeEmpty();
		AxisReport.Evaluate([P("a", true)], [P("a", true)]).Select(a => a.Axis).Should().NotContain(["Trigger", "Cost", "Reliability", "Uplift"]);
	}

	[Test]
	public void Rows_that_stayed_the_same_are_dropped_and_the_notes_of_the_rest_are_renumbered()
	{
		var axis = new AxisStatus(
			"Value",
			"X",
			"q",
			Direction.Mixed,
			"h",
			[
				new AxisRow("same", "1", "1", "", Direction.Same, [1]),
				new AxisRow("w", "1", "0", "", Direction.Worse, [2]),
				new AxisRow("b", "0", "1", "", Direction.Better, [3]),
			],
			["note for the same row", "note for the worse row", "note for the better row"]
		);

		var moved = axis.OnlyMoved()!;

		moved.Rows.Select(r => r.Name).Should().Equal("w", "b");
		moved.Notes.Should().Equal("note for the worse row", "note for the better row");
		moved.Rows.Select(r => r.Notes!.Single()).Should().Equal(1, 2);
		new AxisStatus("g", "a", "q", Direction.Same, "h", [new AxisRow("s", "1", "1", "", Direction.Same)], []).OnlyMoved().Should().BeNull();
	}
}
