using AwesomeAssertions;
using Nullean.Silk.Baselines;
using Nullean.Silk.Cli;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class BaselineTests
{
	private static TrialPoint P(string id, bool pass, int trial = 1, Usage? usage = null, string? triggers = null, string[]? activated = null) =>
		new(id, trial, pass, usage, triggers, activated);

	[Test]
	[Arguments("handling/shouts-once", "handling/shouts-once", true)]
	[Arguments("shouts-once", "handling/shouts-once", true)]
	[Arguments("handling/*", "handling/shouts-once", true)]
	[Arguments("*", "handling/shouts-once", true)]
	[Arguments("shouts-*", "handling/shouts-once", true)]
	[Arguments("**", "uplift/with-skill/pineapple", true)]
	[Arguments("with-skill/*", "uplift/with-skill/pineapple", true)]
	[Arguments("uplift/*", "uplift/with-skill/pineapple", false)]
	[Arguments("uplift/**", "uplift/with-skill/pineapple", true)]
	[Arguments("outs", "handling/shouts-once", false)]
	[Arguments("handling", "handling/shouts-once", false)]
	[Arguments("shout?-once", "handling/shouts-once", true)]
	[Arguments("shout?once", "handling/shouts-once", false)]
	[Arguments("shouts-onc?", "handling/shouts-once", true)]
	public void A_pattern_matches_the_whole_key_a_suffix_from_a_slash_or_a_glob(string pattern, string key, bool matches)
	{
		BaselineStore.Matches(pattern, key).Should().Be(matches);
	}

	[Test]
	public void A_scenarios_file_round_trips_and_keeps_a_line_per_trial()
	{
		var trials = new[] { P("a", true, 1, new Usage(1000, 200, null, 0.0123, 4, null), "s", ["s"]), P("a", false, 2, null, "s", []), };

		var json = BaselineStore.ToJson("a", trials);

		json.Split('\n').Count(l => l.TrimStart().StartsWith("{\"pass\"", StringComparison.Ordinal)).Should().Be(2);
		json.Should().NotContain("\r").And.Contain("\"costUsd\": 0.0123").And.Contain("\"activated\": [\"s\"]");
		var folder = Directory.CreateTempSubdirectory("silk-baseline-").FullName;
		try
		{
			BaselineStore.Write(folder, "suite", null, "a", trials);
			BaselineStore.IsBaseline(folder).Should().BeTrue();
			var read = BaselineStore.Read(folder, _ => "s");
			var back = read[(null, "a")];
			back.Select(t => t.Pass).Should().Equal(true, false);
			back[0].Usage.Should().BeEquivalentTo(new Usage(1000, 200, null, 0.0123, 4, null));
			back[0].Activated.Should().Equal("s");
			back[1].Usage.Should().BeNull();
			back[0].Triggers.Should().Be("s");
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	[Test]
	public void A_baseline_file_that_is_not_one_is_a_format_error()
	{
		var folder = Directory.CreateTempSubdirectory("silk-baseline-").FullName;
		try
		{
			File.WriteAllText(Path.Combine(folder, BaselineStore.ManifestName), "{}");
			File.WriteAllText(Path.Combine(folder, "bad.json"), "{\"trials\":[{\"nope\":1}]}");

			var read = () => BaselineStore.Read(folder, _ => null);

			read.Should().Throw<FormatException>().WithMessage("*bad.json*");
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	[Test]
	public void The_baseline_of_a_suite_lives_beside_it()
	{
		var dir = Directory.CreateTempSubdirectory("silk-fold-").FullName;
		try
		{
			BaselineStore.FolderFor(dir).Should().Be(Path.Combine(dir, ".baseline"));
			BaselineStore.FolderFor(Path.Combine(dir, "x.silk.yaml")).Should().Be(Path.Combine(dir, "x.silk.baseline"));
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	private static IReadOnlyDictionary<(string? Arm, string Scenario), IReadOnlyList<TrialPoint>> Run(
		params (string Id, IReadOnlyList<TrialPoint> Trials)[] scenarios
	) => scenarios.ToDictionary(s => ((string?)null, s.Id), s => s.Trials);

	private static readonly IReadOnlySet<string> Both = new HashSet<string> { "a", "b" };

	[Test]
	public void A_run_that_agrees_is_unchanged_and_one_that_moved_new_or_orphaned_is_pending()
	{
		var accepted = Run(("a", [P("a", true)]), ("b", [P("b", true)]), ("gone", [P("gone", true)]));
		var run = Run(("a", [P("a", true)]), ("b", [P("b", false)]), ("c", [P("c", true)]));

		var standing = BaselineStore.Compare(run, accepted, Both);

		standing
			.Select(s => (s.Scenario, s.State))
			.Should()
			.Equal(
				("a", BaselineStore.State.Unchanged),
				("b", BaselineStore.State.Changed),
				("c", BaselineStore.State.New),
				("gone", BaselineStore.State.Orphan)
			);
		standing[1].Axes.Should().ContainSingle(a => a.Axis == "Outcome");
	}

	[Test]
	public void A_scenario_in_the_baseline_and_the_suite_that_was_not_run_is_left_alone()
	{
		var standing = BaselineStore.Compare(Run(("a", [P("a", true)])), Run(("a", [P("a", true)]), ("b", [P("b", true)])), Both);

		standing.Should().ContainSingle().Which.State.Should().Be(BaselineStore.State.Unchanged);
	}

	private static IReadOnlyList<TrialPoint> Passes(string id, params bool[] passes) => [.. passes.Select((p, i) => P(id, p, i + 1))];

	[Test]
	public void One_trial_of_three_flipping_is_noise_and_two_is_a_change()
	{
		var accepted = Run(("a", Passes("a", true, true, true)));

		BaselineStore.Compare(Run(("a", Passes("a", true, true, false))), accepted, Both)[0].State.Should().Be(BaselineStore.State.Unchanged);
		var moved = BaselineStore.Compare(Run(("a", Passes("a", true, false, false))), accepted, Both)[0];
		moved.State.Should().Be(BaselineStore.State.Changed);
		moved.Axes.Select(a => a.Axis).Should().Contain("Outcome");
		BaselineStore.Compare(Run(("a", Passes("a", false, false, false))), accepted, Both)[0].State.Should().Be(BaselineStore.State.Changed);
		BaselineStore
			.Compare(Run(("a", Passes("a", false, true, true))), Run(("a", Passes("a", false, false, false))), Both)[0]
			.State
			.Should()
			.Be(BaselineStore.State.Changed);
	}

	[Test]
	public void A_single_trial_baseline_flips_whole()
	{
		BaselineStore.Compare(Run(("a", [P("a", false)])), Run(("a", [P("a", true)])), Both)[0].State.Should().Be(BaselineStore.State.Changed);
	}

	[Test]
	public void Cost_is_not_part_of_the_check_however_far_it_moved()
	{
		var cheap = Run(("a", [.. Enumerable.Range(1, 3).Select(i => P("a", true, i, new Usage(1000, 1000, null, 1.0, 10, null)))]));
		var dear = Run(("a", [.. Enumerable.Range(1, 3).Select(i => P("a", true, i, new Usage(9000, 9000, null, 9.0, 90, null)))]));

		BaselineStore.Compare(dear, cheap, Both)[0].State.Should().Be(BaselineStore.State.Unchanged);
	}

	[Test]
	public void A_skill_that_stopped_loading_moves_the_standing()
	{
		var accepted = Run(("a", [P("a", true, triggers: "s", activated: ["s"])]));

		var standing = BaselineStore.Compare(Run(("a", [P("a", true, triggers: "s", activated: [])])), accepted, Both);

		standing[0].State.Should().Be(BaselineStore.State.Changed);
		standing[0].Axes.Should().ContainSingle(a => a.Axis == "Trigger");
	}

	/// <summary>A suite folder with scenarios, and run folders to compare with it.</summary>
	private sealed class Repo : IDisposable
	{
		public Repo(params string[] scenarios)
		{
			Root = Directory.CreateTempSubdirectory("silk-accept-").FullName;
			Suite = Path.Combine(Root, "suite");
			Directory.CreateDirectory(Suite);
			File.WriteAllText(Path.Combine(Suite, "suite.yaml"), "name: demo\n");
			foreach (var s in scenarios)
				File.WriteAllText(Path.Combine(Suite, s + ".yaml"), $"prompt: p\nsuccess_criteria: c\n");
		}

		public string Root { get; }

		public string Suite { get; }

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public string Baseline => Path.Combine(Suite, ".baseline");

		/// <summary>A saved run in <c>runs/{name}</c> in which each scenario passed or not, at the given cost.</summary>
		public string Run(string name, params (string Id, bool Pass, double Cost)[] results)
		{
			var dir = Path.Combine(Root, "runs", name);
			Directory.CreateDirectory(dir);
			File.WriteAllText(
				Path.Combine(dir, "results.json"),
				"{\"suite\":\"demo\",\"agent\":\"fake\",\"scenarios\":[" + string.Join(
					",",
					results.Select(r => $"{{\"id\":\"{r.Id}\",\"outcomes\":[{(r.Pass ? "true" : "false")}]}}")
				) + "]}"
			);
			foreach (var r in results)
			{
				File.WriteAllText(
					Path.Combine(dir, r.Id + ".trial.json"),
					"{\"transcript\":{\"toolCalls\":[],\"usage\":{\"inputTokens\":100,\"outputTokens\":10,\"cachedTokens\":0,\"costUsd\":" + r.Cost.ToString(
						System.Globalization.CultureInfo.InvariantCulture
					) + ",\"turns\":3,\"durationMs\":100}}}"
				);
			}

			return dir;
		}

		public SilkCli Cli() => new(Output, Error, Root, _ => null, _ => null, _ => new FakeJudge(true));

		/// <summary>Runs <c>status</c> from the repo root with the run given, after clearing what was said.</summary>
		public sealed class Quiet(Repo repo)
		{
			public int Status(string? run)
			{
				repo.Output.GetStringBuilder().Clear();
				repo.Error.GetStringBuilder().Clear();
				return repo.Cli().Status([repo.Suite], run);
			}
		}

		public void Dispose() => Directory.Delete(Root, true);
	}

	[Test]
	public void Without_a_baseline_every_scenario_is_new_and_status_exits_one_and_says_how_to_accept()
	{
		using var repo = new Repo("one", "two");
		var run = repo.Run("r1", ("one", true, 0.1), ("two", true, 0.1));

		var code = repo.Cli().Status([repo.Suite], run);

		code.Should().Be(1);
		var said = repo.Output.ToString();
		said.Should().Contain("demo: 2 scenario(s), 2 pending").And.Contain("new     demo/one").And.Contain("new     demo/two");
		said.Should().Contain("silk accept").And.Contain("--all");
	}

	[Test]
	public void The_accept_hint_names_facts_only_when_there_are_facts()
	{
		using var repo = new Repo("one");
		var run = repo.Run("r1", ("one", true, 0.1));

		// the command line always passes its options, facts or no facts
		repo.Cli().Status([repo.Suite], run, new SilkCli.FactOptions(false, [], null)).Should().Be(1);

		repo.Output.ToString().Should().Contain("silk accept").And.NotContain("--facts");
	}

	[Test]
	public void Accepting_everything_writes_the_files_and_the_next_status_is_clean()
	{
		using var repo = new Repo("one", "two");
		var run = repo.Run("r1", ("one", true, 0.1), ("two", false, 0.1));

		repo.Cli().Accept([repo.Suite], true, run).Should().Be(0, repo.Error.ToString());

		repo.Output.ToString().Should().Contain("accepted  demo/one").And.Contain("accepted  demo/two");
		File.Exists(Path.Combine(repo.Baseline, "baseline.json")).Should().BeTrue();
		File.ReadAllText(Path.Combine(repo.Baseline, "two.json")).Should().Contain("\"pass\": false");
		var again = new Repo.Quiet(repo);
		again.Status(run).Should().Be(0);
		repo.Output.ToString().Should().Contain("The run agrees with the accepted baseline.");
	}

	[Test]
	public void A_scenario_that_moved_is_changed_until_it_is_accepted_and_a_pattern_accepts_only_what_it_matches()
	{
		using var repo = new Repo("one", "two");
		repo.Cli().Accept([repo.Suite], true, repo.Run("r1", ("one", true, 0.1), ("two", true, 0.1))).Should().Be(0);
		var second = repo.Run("r2", ("one", false, 0.1), ("two", false, 0.1));

		var status = new Repo.Quiet(repo).Status(second);
		status.Should().Be(1);
		repo.Output.ToString().Should().Contain("changed demo/one").And.Contain("Outcome: one  1/1 → 0/1 (-100 pts)  worse");

		repo.Cli().Accept([repo.Suite, "one"], false, second).Should().Be(0, repo.Error.ToString());

		File.ReadAllText(Path.Combine(repo.Baseline, "one.json")).Should().Contain("\"pass\": false");
		File.ReadAllText(Path.Combine(repo.Baseline, "two.json")).Should().Contain("\"pass\": true");
		new Repo.Quiet(repo).Status(second).Should().Be(1);
	}

	[Test]
	public void A_pattern_that_matches_nothing_pending_is_an_error_and_writes_nothing()
	{
		using var repo = new Repo("one");
		var run = repo.Run("r1", ("one", true, 0.1));
		repo.Cli().Accept([repo.Suite], true, run).Should().Be(0);
		var before = File.ReadAllText(Path.Combine(repo.Baseline, "one.json"));

		var code = repo.Cli().Accept([repo.Suite, "one"], false, repo.Run("r2", ("one", true, 0.1)));
		var typo = repo.Cli().Accept([repo.Suite, "nope"], false, repo.Run("r3", ("one", false, 0.1)));

		code.Should().Be(2);
		typo.Should().Be(2);
		repo.Error.ToString().Should().Contain("no pending scenario matches 'one'").And.Contain("'nope'");
		File.ReadAllText(Path.Combine(repo.Baseline, "one.json")).Should().Be(before);
	}

	[Test]
	public void Naming_no_scenarios_and_not_passing_all_is_a_usage_error()
	{
		using var repo = new Repo("one");

		repo.Cli().Accept([repo.Suite], false, repo.Run("r1", ("one", true, 0.1))).Should().Be(2);

		repo.Error.ToString().Should().Contain("--all");
		Directory.Exists(repo.Baseline).Should().BeFalse();
	}

	[Test]
	public void A_baseline_for_a_scenario_the_suite_no_longer_has_is_an_orphan_and_accepting_it_deletes_it()
	{
		using var repo = new Repo("one");
		repo.Cli().Accept([repo.Suite], true, repo.Run("r1", ("one", true, 0.1))).Should().Be(0);
		BaselineStore.Write(repo.Baseline, "demo", null, "gone", [P("gone", true)]);

		new Repo.Quiet(repo).Status(repo.Run("r2", ("one", true, 0.1))).Should().Be(1);
		repo.Output.ToString().Should().Contain("orphan  demo/gone");
		repo.Cli().Accept([repo.Suite, "gone"], false, repo.Run("r2", ("one", true, 0.1))).Should().Be(0, repo.Error.ToString());

		File.Exists(Path.Combine(repo.Baseline, "gone.json")).Should().BeFalse();
		File.Exists(Path.Combine(repo.Baseline, "one.json")).Should().BeTrue();
	}

	[Test]
	public void A_run_folder_that_does_not_exist_is_a_usage_error()
	{
		using var repo = new Repo("one");

		repo.Cli().Status([repo.Suite], Path.Combine(repo.Root, "nope")).Should().Be(2);

		repo.Error.ToString().Should().Contain("no run to compare");
	}

	[Test]
	public void The_newest_run_under_silk_runs_is_used_when_no_run_is_given()
	{
		using var repo = new Repo("one");
		var runs = Path.Combine(repo.Root, ".silk", "runs");
		Directory.CreateDirectory(runs);
		var old = repo.Run("20240101-000000", ("one", false, 0.1));
		var recent = repo.Run("20250101-000000", ("one", true, 0.1));
		Directory.Move(old, Path.Combine(runs, "20240101-000000"));
		Directory.Move(recent, Path.Combine(runs, "20250101-000000"));
		repo.Cli().Accept([repo.Suite], true, Path.Combine(runs, "20250101-000000")).Should().Be(0);

		new Repo.Quiet(repo).Status(null).Should().Be(0);
	}
}
