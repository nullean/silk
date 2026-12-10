using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Reporting;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class StatisticsTests
{
	// reference values computed independently with Python's math.comb and the Wilson formula

	[Test]
	public void Pass_at_k_and_pass_hat_k_match_the_combinatorial_definitions()
	{
		Statistics.PassAtK(10, 3, 2).Should().BeApproximately(0.5333333333, 1e-9);
		Statistics.PassHatK(10, 3, 2).Should().BeApproximately(0.0666666667, 1e-9);
		Statistics.PassAtK(10, 3, 1).Should().BeApproximately(0.3, 1e-9);
		Statistics.PassHatK(10, 3, 1).Should().BeApproximately(0.3, 1e-9);
	}

	[Test]
	public void With_k_equal_to_n_they_are_any_pass_and_all_pass()
	{
		Statistics.PassAtK(4, 0, 4).Should().Be(0);
		Statistics.PassAtK(4, 1, 4).Should().Be(1);
		Statistics.PassHatK(4, 3, 4).Should().Be(0);
		Statistics.PassHatK(4, 4, 4).Should().Be(1);
	}

	[Test]
	public void Pass_at_k_is_one_when_fewer_than_k_trials_failed_so_one_must_be_drawn_a_pass()
	{
		Statistics.PassAtK(5, 4, 2).Should().Be(1);
	}

	[Test]
	[Arguments(0, 1, 1)]
	[Arguments(5, 6, 1)]
	[Arguments(5, 5, 6)]
	[Arguments(5, -1, 1)]
	public void Impossible_inputs_are_refused(int n, int c, int k)
	{
		var atK = () => Statistics.PassAtK(n, c, k);
		var hatK = () => Statistics.PassHatK(n, c, k);

		atK.Should().Throw<ArgumentOutOfRangeException>();
		hatK.Should().Throw<ArgumentOutOfRangeException>();
	}

	[Test]
	public void The_wilson_interval_matches_reference_values_and_stays_inside_zero_and_one()
	{
		var (low, high) = Statistics.Wilson(8, 10);
		low.Should().BeApproximately(0.49015685, 1e-7);
		high.Should().BeApproximately(0.94331905, 1e-7);
		Statistics.Wilson(0, 5).Low.Should().Be(0);
		Statistics.Wilson(0, 5).High.Should().BeApproximately(0.43449149, 1e-7);
		Statistics.Wilson(5, 5).High.Should().Be(1);
		Statistics.Wilson(5, 5).Low.Should().BeApproximately(0.56550851, 1e-7);
	}

	[Test]
	public void The_randomization_test_is_exact_for_small_samples()
	{
		Statistics.RandomizationTest([1, 1, 1]).Should().Be(0.25);
		Statistics.RandomizationTest([1, 1, 1, 1, 1]).Should().Be(0.0625);
		Statistics.RandomizationTest([1, -1, 1, 1]).Should().Be(0.625);
		Statistics.RandomizationTest([0, 0, 0]).Should().Be(1);
		Statistics.RandomizationTest([]).Should().Be(1);
	}

	[Test]
	public void With_many_pairs_it_samples_with_a_fixed_seed_so_the_answer_is_stable_and_sensible()
	{
		var all = Enumerable.Repeat(1.0, 30).ToList();
		var balanced = Enumerable.Range(0, 30).Select(i => i % 2 == 0 ? 1.0 : -1.0).ToList();

		Statistics.RandomizationTest(all).Should().BeLessThan(0.001).And.BeGreaterThan(0, "the observed arrangement itself is always counted");
		Statistics.RandomizationTest(balanced).Should().BeGreaterThan(0.9);
		Statistics.RandomizationTest(all).Should().Be(Statistics.RandomizationTest(all));
	}
}

public class RunSummaryTests
{
	private static RunSummary Summary(string agent, params (string Id, bool[] Outcomes)[] scenarios) =>
		new("suite", agent, [.. scenarios.Select(s => new ScenarioScore(s.Id, s.Outcomes))]);

	[Test]
	public void A_summary_survives_a_round_trip()
	{
		var original = Summary("claude", ("a", [true, false, true]), ("b", [false]));

		var back = RunSummary.FromJson(original.ToJson());

		back.Suite.Should().Be("suite");
		back.Agent.Should().Be("claude");
		back.Scenarios.Select(s => (s.Id, s.Passes, s.Trials)).Should().Equal(("a", 2, 3), ("b", 0, 1));
		back.Scenarios[0].Outcomes.Should().Equal(true, false, true);
	}

	[Test]
	public void Something_that_is_not_a_results_file_is_a_format_error()
	{
		var a = () => RunSummary.FromJson("[]");
		var b = () => RunSummary.FromJson("{}");
		var c = () => RunSummary.FromJson("""{"scenarios":[{"id":"x"}]}""");
		var d = () => RunSummary.FromJson("nope");

		a.Should().Throw<FormatException>();
		b.Should().Throw<FormatException>();
		c.Should().Throw<FormatException>();
		d.Should().Throw<FormatException>();
	}

	[Test]
	public void The_table_shows_pass_at_n_and_pass_hat_n_only_for_repeated_trials_and_warns_the_interval_is_optimistic()
	{
		var repeated = Summary("claude", ("a", [true, true, false]), ("b", [false, false, false])).RenderTable();
		var single = Summary("claude", ("a", [true]), ("b", [false])).RenderTable();

		repeated.Should().Contain("| a | 2/3 | 1 | 0 |").And.Contain("| b | 0/3 | 0 | 0 |").And.Contain("2/6 = 33%").And.Contain("optimistic");
		single.Should().Contain("| a | 1/1 |").And.NotContain("pass@n").And.NotContain("optimistic").And.Contain("1/2 = 50%");
	}

	[Test]
	public void A_comparison_pairs_by_id_counts_wins_ties_and_losses_and_reports_unpaired_scenarios()
	{
		var baseline = Summary("claude", ("a", [false, false]), ("b", [true, true]), ("c", [true, false]), ("d", [false]), ("only-base", [true]));
		var candidate = Summary("codex", ("a", [true, true]), ("b", [true, true]), ("c", [false, false]), ("d", [true]), ("only-cand", [true]));

		var c = Comparison.Compute(baseline, candidate);

		c.Paired.Should().Be(4);
		c.Unpaired.Should().Be(2);
		(c.Wins, c.Ties, c.Losses).Should().Be((2, 1, 1));
		c.BaselineMean.Should().BeApproximately((0 + 1 + 0.5 + 0) / 4, 1e-9);
		c.CandidateMean.Should().BeApproximately((1 + 1 + 0 + 1) / 4.0, 1e-9);
		c.MeanDelta.Should().BeApproximately(1.5 / 4, 1e-9);
		c.Deltas.Select(d => d.Id).Should().Equal("a", "d", "c");
		c.Deltas[0].Delta.Should().BeApproximately(1, 1e-9);
		c.PValue.Should().BeApproximately(Statistics.RandomizationTest([1, 0, -0.5, 1]), 1e-12);
		c.Render().Should().Contain("wins 2, ties 1, losses 1").And.Contain("Fewer than 5 pairs");
	}

	[Test]
	public void Scenarios_with_no_trials_are_not_paired()
	{
		var c = Comparison.Compute(Summary("a", ("x", [])), Summary("b", ("x", [true])));

		c.Paired.Should().Be(0);
		c.PValue.Should().BeNull();
	}
}

public class TrialsCommandTests
{
	private const string Suite = "name: t\ntrials: 3\nscenarios:\n  - id: one\n    prompt: p\n    success_criteria: c\n";

	private static (SilkCli Cli, StringWriter Output, StringWriter Error) Make(string dir, Func<int, bool> judgePassOnCall)
	{
		var output = new StringWriter();
		var error = new StringWriter();
		var calls = 0;
		var judge = new ScriptedJudge(() => judgePassOnCall(++calls));
		return (new SilkCli(
			output,
			error,
			dir,
			_ => null,
			n => n == "fake" ? new FakeAgent(_ => Run([Call("shout", "echo")])) : null,
			_ => judge
		), output, error);
	}

	private sealed class ScriptedJudge(Func<bool> pass) : Nullean.Silk.Judging.IJudge
	{
		public Task<Nullean.Silk.Judging.Verdict> GradeAsync(
			Nullean.Silk.Judging.JudgeRequest request,
			Transcript transcript,
			CancellationToken cancellationToken
		) => Task.FromResult(new Nullean.Silk.Judging.Verdict(pass(), "scripted"));
	}

	private static async Task<(int Code, string Dir, StringWriter Output)> RunSuite(string yaml, int? trials, Func<int, bool> pass)
	{
		var dir = Directory.CreateTempSubdirectory("silk-trials-").FullName;
		var suite = Path.Combine(dir, "t.silk.yaml");
		File.WriteAllText(suite, yaml);
		var (cli, output, _) = Make(dir, pass);
		var code = await cli.RunAsync(suite, "fake", null, Path.Combine(dir, "run"), new JudgeChoice("cli", null, null), trials, CancellationToken.None);
		return (code, dir, output);
	}

	[Test]
	public async Task The_suites_trials_run_each_scenario_that_many_times_and_the_scores_are_saved_and_shown()
	{
		var (code, dir, output) = await RunSuite(Suite, null, call => call != 2);
		try
		{
			code.Should().Be(1);
			output.ToString().Should().Contain("(trial 1/3)").And.Contain("(trial 3/3)").And.Contain("2/3 passed").And.Contain("| one | 2/3 | 1 | 0 |");
			var summary = RunSummary.FromJson(File.ReadAllText(Path.Combine(dir, "run", "results.json")));
			summary.Scenarios.Single().Outcomes.Should().Equal(true, false, true);
			Directory
				.GetFiles(Path.Combine(dir, "run"), "*.trial.json")
				.Select(Path.GetFileName)
				.Order()
				.Should()
				.Equal("one.t1.trial.json", "one.t2.trial.json", "one.t3.trial.json");
			File.ReadAllText(Path.Combine(dir, "run", "report.md")).Should().Contain("(trial 2)").And.Contain("2/3 trials passed");
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task The_trials_option_overrides_the_suite_and_a_single_trial_keeps_the_plain_file_names()
	{
		var (code, dir, _) = await RunSuite(Suite, 1, _ => true);
		try
		{
			code.Should().Be(0);
			File.Exists(Path.Combine(dir, "run", "one.trial.json")).Should().BeTrue();
			RunSummary.FromJson(File.ReadAllText(Path.Combine(dir, "run", "results.json"))).Scenarios.Single().Trials.Should().Be(1);
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task Zero_trials_is_a_usage_error()
	{
		var (code, dir, _) = await RunSuite(Suite, 0, _ => true);
		Directory.Delete(dir, true);

		code.Should().Be(2);
	}

	private const string Mixed =
		"name: t\ntrials: 3\nscenarios:\n  - {id: two, prompt: p, success_criteria: c, trials: 2}\n  - {id: solo, prompt: p, success_criteria: c, trials: 1}\n  - {id: suite, prompt: p, success_criteria: c}\n";

	[Test]
	public async Task A_scenarios_own_trials_override_the_suites_and_each_scenario_is_named_by_its_own_count()
	{
		var (code, dir, output) = await RunSuite(Mixed, null, _ => true);
		try
		{
			code.Should().Be(0);
			Directory
				.GetFiles(Path.Combine(dir, "run"), "*.trial.json")
				.Select(Path.GetFileName)
				.Order()
				.Should()
				.Equal("solo.trial.json", "suite.t1.trial.json", "suite.t2.trial.json", "suite.t3.trial.json", "two.t1.trial.json", "two.t2.trial.json");
			RunSummary
				.FromJson(File.ReadAllText(Path.Combine(dir, "run", "results.json")))
				.Scenarios
				.Select(x => (x.Id, x.Trials))
				.Should()
				.Equal(("two", 2), ("solo", 1), ("suite", 3));
			output.ToString().Should().Contain("=== solo ===").And.Contain("=== two (trial 2/2) ===").And.Contain("=== suite (trial 3/3) ===");
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task The_trials_option_overrides_a_scenarios_own_trials()
	{
		var (code, dir, _) = await RunSuite(Mixed, 1, _ => true);
		try
		{
			code.Should().Be(0);
			Directory
				.GetFiles(Path.Combine(dir, "run"), "*.trial.json")
				.Select(Path.GetFileName)
				.Order()
				.Should()
				.Equal("solo.trial.json", "suite.trial.json", "two.trial.json");
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task Grading_a_run_with_mixed_trial_counts_grades_every_trial_again()
	{
		var (_, dir, _) = await RunSuite(Mixed, null, _ => false);
		try
		{
			var (cli, _, error) = Make(dir, _ => true);

			var code = await cli.GradeAsync(
				Path.Combine(dir, "t.silk.yaml"),
				Path.Combine(dir, "run"),
				null,
				null,
				new JudgeChoice("cli", null, null),
				CancellationToken.None
			);

			code.Should().Be(0, error.ToString());
			RunSummary
				.FromJson(File.ReadAllText(Path.Combine(dir, "run", "results.regrade.json")))
				.Scenarios
				.Select(x => (x.Id, x.Trials, Passes: x.Passes))
				.Should()
				.Equal(("two", 2, 2), ("solo", 1, 1), ("suite", 3, 3));
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task Grading_a_multi_trial_run_grades_every_trial_again()
	{
		var (_, dir, _) = await RunSuite(Suite, null, _ => false);
		try
		{
			var (cli, output, error) = Make(dir, _ => true);

			var code = await cli.GradeAsync(
				Path.Combine(dir, "t.silk.yaml"),
				Path.Combine(dir, "run"),
				null,
				null,
				new JudgeChoice("cli", null, null),
				CancellationToken.None
			);

			code.Should().Be(0, error.ToString());
			output.ToString().Should().Contain("(trial 3)").And.Contain("3/3 passed");
			RunSummary
				.FromJson(File.ReadAllText(Path.Combine(dir, "run", "results.regrade.json")))
				.Scenarios
				.Single()
				.Outcomes
				.Should()
				.Equal(true, true, true);
			RunSummary.FromJson(File.ReadAllText(Path.Combine(dir, "run", "results.json"))).Scenarios.Single().Outcomes.Should().Equal(false, false, false);
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task Compare_reads_run_folders_and_applies_the_regression_gate()
	{
		var (_, good, _) = await RunSuite(Suite, null, _ => true);
		var (_, bad, _) = await RunSuite(Suite, null, _ => false);
		try
		{
			var output = new StringWriter();
			var error = new StringWriter();
			var cli = new SilkCli(output, error, good, _ => null, _ => null, _ => null!);
			var run = (string d) => Path.Combine(d, "run");

			cli.Compare(run(good), run(good), 0).Should().Be(0);
			cli.Compare(run(good), run(bad), null).Should().Be(0, "without a gate a regression is reported, not failed");
			output.ToString().Should().Contain("100% -> 0%").And.Contain("-100%");
			cli.Compare(run(good), run(bad), 0.5).Should().Be(1);
			cli.Compare(run(good), run(bad), 1.0).Should().Be(0);
			cli.Compare(run(bad), run(good), 0).Should().Be(0, "an improvement never trips the gate");
			cli.Compare(Path.Combine(good, "nope"), run(good), null).Should().Be(2);
			output.ToString().Should().Contain("more than the allowed 50%");
		}
		finally
		{
			Directory.Delete(good, true);
			Directory.Delete(bad, true);
		}
	}
}

public class SuiteTrialsTests
{
	[Test]
	public void Trials_default_to_one_are_read_from_the_suite_and_must_be_positive()
	{
		var minimal = "name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}\n";

		Nullean.Silk.Model.SuiteLoader.Parse(minimal).Trials.Should().Be(1);
		Nullean.Silk.Model.SuiteLoader.Parse("trials: 4\n" + minimal).Trials.Should().Be(4);
		var zero = () => Nullean.Silk.Model.SuiteLoader.Parse("trials: 0\n" + minimal);
		zero.Should().Throw<FormatException>().WithMessage("*at least 1*");
	}

	[Test]
	public void A_report_of_repeated_trials_says_trials_and_summarizes_per_scenario()
	{
		var result = new ScenarioResult("s", "p", Run([]), new Nullean.Silk.Judging.Verdict(true, "x"), [], 2);

		Report.Render("suite", "claude", [result]).Should().Contain("1/1 trials passed").And.Contain("| s | 1/1 |").And.Contain("## ✓ s (trial 2)");
		Report.Summarize("suite", "claude", [result, result with { Trial = 1 }]).Scenarios.Single().Outcomes.Should().Equal(true, true);
	}
}
