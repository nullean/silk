using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Reporting;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class ArmLoaderTests
{
	private const string Scenarios = "scenarios:\n  - id: s\n    prompt: p\n    success_criteria: c\n";

	private static Suite Load(string head) => SuiteLoader.Parse("name: a\n" + head + "\n" + Scenarios);

	private static string Message(string head) => ((Action)(() => Load(head))).Should().Throw<FormatException>().Which.Message;

	[Test]
	public void An_arm_may_set_its_own_mcp_servers_model_and_agent()
	{
		var suite = Load(
			"""
			environment:
			  mcp:
			    docs: {type: http, url: 'https://example.test/mcp'}
			arms:
			  with: {model: sonnet, agent: codex, mcp: {other: {command: tool, args: [a]}}}
			  without: {mcp: {}}
			  plain: {}
			baseline: plain
			"""
		);

		var with = suite.Arms!["with"];
		with.Model.Should().Be("sonnet");
		with.Agent.Should().Be("codex");
		with.Mcp!.Select(m => m.Name).Should().Equal("other");
		suite.Arms["without"].Mcp.Should().BeEmpty("an empty map switches every server off, which is not the same as inheriting the suite's");
		suite.Arms["plain"].Mcp.Should().BeNull("an arm that names none keeps the suite's");
		suite.Arms["plain"].Model.Should().BeNull();
		suite.Baseline.Should().Be("plain");
	}

	[Test]
	public void A_baseline_that_is_not_an_arm_is_refused_with_the_arms_it_could_name()
	{
		Message("arms:\n  a: {}\n  b: {}\nbaseline: c").Should().Contain("baseline 'c' is not an arm").And.Contain("a, b");
		Message("baseline: c").Should().Contain("the suite has none");
	}

	[Test]
	public void An_empty_arm_model_or_agent_is_refused()
	{
		Message("arms:\n  a: {model: ' '}").Should().Contain("arms.a.model is empty");
		Message("arms:\n  a: {agent: ' '}").Should().Contain("arms.a.agent is empty");
	}

	[Test]
	public void A_suite_without_a_baseline_key_has_none()
	{
		Load("arms:\n  a: {}").Baseline.Should().BeNull();
	}
}

public class ArmRunTests
{
	private const string Yaml =
		"""
		name: sx
		environment:
		  mcp:
		    docs: {command: docs-tool}
		model: suite-model
		arms:
		  one: {}
		  two: {model: arm-model, mcp: {}}
		  three: {mcp: {extra: {command: extra-tool}}, agent: other}
		scenarios:
		  - id: first
		    prompt: p
		    success_criteria: c
		  - id: second
		    prompt: p
		    success_criteria: c
		""";

	private sealed class Env : IDisposable
	{
		private readonly TempDir _dir = new();

		public Env(string yaml = Yaml)
		{
			SuitePath = Path.Combine(_dir.Path, "t.silk.yaml");
			File.WriteAllText(SuitePath, yaml);
			Main = new FakeAgent(_ => Run([], new Usage(null, null, null, 0.5, null, null)));
			Other = new FakeAgent(_ => Run([], new Usage(null, null, null, 0.25, null, null)), name: "other");
		}

		public string SuitePath { get; }

		public string Dir => _dir.Path;

		public FakeAgent Main { get; }

		public FakeAgent Other { get; }

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public SilkCli Cli(Func<IJudge>? judge = null) =>
			new(
				Output,
				Error,
				_dir.Path,
				_ => null,
				name =>
					name switch
					{
						"main" => Main,
						"other" => Other,
						_ => null
					},
				_ => judge?.Invoke() ?? new FakeJudge(true)
			);

		public Task<int> Go(string? arm = null, string? baselineArm = null, string? output = null, string agent = "main", string? model = null) =>
			Cli().RunAsync(
				SuitePath,
				agent,
				null,
				output ?? Path.Combine(_dir.Path, "out"),
				new JudgeChoice("cli", null, null),
				null,
				CancellationToken.None,
				arm,
				agentModel: model,
				baselineArmName: baselineArm
			);

		public void Dispose() => _dir.Dispose();
	}

	[Test]
	public async Task Each_arm_runs_with_its_own_model_and_servers()
	{
		using var env = new Env();

		(await env.Go()).Should().Be(0);

		var specs = env.Main.Specs;
		specs.Should().HaveCount(4, "arms one and two, two scenarios each; arm three runs on the other agent");
		specs.Take(2).Should().OnlyContain(s => s.Model == "suite-model" && s.McpServers.Select(m => m.Name).SequenceEqual(new[] { "docs" }));
		specs.Skip(2).Should().OnlyContain(s => s.Model == "arm-model" && s.McpServers.Count == 0);
		env.Other.Specs.Should().HaveCount(2);
		env
			.Other
			.Specs
			.Should()
			.OnlyContain(
				s => s.Model == "suite-model" && s.McpServers.Select(m => m.Name).SequenceEqual(new[] { "extra" }),
				"an arm's servers replace the suite's"
			);
	}

	[Test]
	public async Task The_arm_model_beats_agent_model_only_when_the_arm_names_one()
	{
		using var env = new Env();

		await env.Go(model: "flag-model");

		env.Main.Specs.Take(2).Should().OnlyContain(s => s.Model == "flag-model");
		env
			.Main
			.Specs
			.Skip(2)
			.Should()
			.OnlyContain(s => s.Model == "arm-model", "the arm is what is being compared, so its own model wins over the one flag for the run");
	}

	[Test]
	public async Task An_arm_that_names_an_unknown_agent_stops_before_anything_runs()
	{
		using var env = new Env(Yaml.Replace("agent: other", "agent: nope", StringComparison.Ordinal));

		(await env.Go()).Should().Be(2);

		env.Error.ToString().Should().Contain("arm 'three' names an unknown agent 'nope'");
		env.Main.Specs.Should().BeEmpty();
	}

	[Test]
	public async Task The_report_names_the_agent_each_arm_ran_on()
	{
		using var env = new Env();
		var output = Path.Combine(env.Dir, "out");

		await env.Go(output: output);

		RunSummary.FromJson(File.ReadAllText(Path.Combine(output, "three", "results.json"))).Agent.Should().Be("other");
		File.ReadAllText(Path.Combine(output, "three", "first.trial.json")).Should().Contain("\"agent\": \"other\"");
		RunSummary.FromJson(File.ReadAllText(Path.Combine(output, "one", "results.json"))).Agent.Should().Be("fake");
		File.ReadAllText(Path.Combine(output, "one", "first.trial.json")).Should().Contain("\"agent\": \"fake\"");
	}

	[Test]
	public async Task Every_arm_is_compared_with_the_first_by_default_and_summarised_in_one_table()
	{
		using var env = new Env();

		await env.Go();

		var text = env.Output.ToString();
		text.Should().Contain("one vs two:").And.Contain("one vs three:").And.NotContain("two vs three");
		text.Should().Contain("one (baseline)").And.Contain("pass rate");
	}

	[Test]
	public async Task The_suites_baseline_names_the_arm_the_others_are_compared_with()
	{
		using var env = new Env(Yaml.Replace("scenarios:", "baseline: two\nscenarios:", StringComparison.Ordinal));

		await env.Go();

		env.Output.ToString().Should().Contain("two vs one:").And.Contain("two vs three:").And.Contain("two (baseline)").And.NotContain("one vs two");
	}

	[Test]
	public async Task The_baseline_arm_flag_beats_the_suites_baseline()
	{
		using var env = new Env(Yaml.Replace("scenarios:", "baseline: two\nscenarios:", StringComparison.Ordinal));

		await env.Go(baselineArm: "three");

		env.Output.ToString().Should().Contain("three vs one:").And.Contain("three (baseline)").And.NotContain("two vs");
	}

	[Test]
	public async Task A_baseline_arm_that_does_not_run_is_a_usage_error_before_any_agent_runs()
	{
		using var env = new Env();

		(await env.Go(baselineArm: "nope")).Should().Be(2);
		env.Error.ToString().Should().Contain("--baseline-arm 'nope' is not among the arms that run");
		(await env.Go(arm: "one", baselineArm: "two")).Should().Be(2);
		env.Main.Specs.Should().BeEmpty();
	}

	[Test]
	public async Task Two_arms_print_no_table_because_the_comparison_already_is_one()
	{
		using var env = new Env("name: s\narms:\n  a: {}\n  b: {}\nscenarios:\n  - id: x\n    prompt: p\n    success_criteria: c\n");

		await env.Go();

		env.Output.ToString().Should().Contain("a vs b:").And.NotContain("(baseline)");
	}
}

public class ComparisonTableTests
{
	private static RunSummary Summary(params (string Id, bool[] Outcomes)[] scenarios) =>
		new("s", "fake", [.. scenarios.Select(s => new ScenarioScore(s.Id, s.Outcomes))]);

	[Test]
	public void The_baseline_comes_first_and_every_candidate_gets_its_change_and_record()
	{
		var table = ComparisonTable.Render([
			("base", Summary(("a", [true, true]), ("b", [false, false]))),
			("better", Summary(("a", [true, true]), ("b", [true, true]))),
			("worse", Summary(("a", [false, false]), ("b", [false, false])))
		]);

		var lines = table.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		lines[0].Should().StartWith("run").And.Contain("pass rate");
		lines[1].Should().StartWith("base (baseline)").And.Contain("50%");
		lines[2].Should().StartWith("better").And.Contain("100%").And.Contain("+50.0%").And.Contain("1/1/0");
		lines[3].Should().StartWith("worse").And.Contain("0%").And.Contain("-50.0%").And.Contain("0/1/1");
	}

	[Test]
	public void A_candidate_with_no_scenario_in_common_says_so_instead_of_a_change()
	{
		var table = ComparisonTable.Render([("base", Summary(("a", [true]))), ("other", Summary(("z", [true])))]);

		table.Should().Contain("n/a");
	}
}

public class CompareManyTests
{
	private sealed class Runs : IDisposable
	{
		private readonly TempDir _dir = new();

		public string Dir => _dir.Path;

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public SilkCli Cli() => new(Output, Error, _dir.Path, _ => null, _ => null, _ => new FakeJudge(true));

		/// <summary>A run written by silk run itself, whose agent passes or fails every scenario as told.</summary>
		public async Task<string> Make(string name, bool pass, double? cost = null, bool estimated = false, bool onlyFirstPriced = false)
		{
			var suite = Path.Combine(_dir.Path, "t.silk.yaml");
			File.WriteAllText(
				suite,
				"name: s\nscenarios:\n  - id: x\n    prompt: p\n    success_criteria: c\n  - id: y\n    prompt: p\n    success_criteria: c\n"
			);
			var cli = new SilkCli(
				Output,
				Error,
				_dir.Path,
				_ => null,
				_ =>
				{
					var calls = 0;
					return new FakeAgent(
						_ => Run([], cost is null || (onlyFirstPriced && calls++ > 0) ? null : new Usage(null, null, null, cost, null, null, null, estimated))
					);
				},
				_ => new FakeJudge(pass)
			);
			var folder = Path.Combine(_dir.Path, "runs", name);
			await cli.RunAsync(suite, "fake", null, folder, new JudgeChoice("cli", null, null), null, CancellationToken.None);
			Output.GetStringBuilder().Clear();
			return folder;
		}

		public void Dispose() => _dir.Dispose();
	}

	[Test]
	public async Task Several_candidates_are_each_compared_and_summarised_in_one_table()
	{
		using var runs = new Runs();
		var good = await runs.Make("good", true);
		var bad = await runs.Make("bad", false);

		runs.Cli().Compare(good, [good, bad], null).Should().Be(0);

		var text = runs.Output.ToString();
		text.Should().Contain("good vs good:").And.Contain("good vs bad:").And.Contain("good (baseline)").And.Contain("-100.0%");
	}

	[Test]
	public async Task The_regression_gate_fails_when_any_candidate_fell_and_names_it()
	{
		using var runs = new Runs();
		var good = await runs.Make("good", true);
		var bad = await runs.Make("bad", false);

		runs.Cli().Compare(good, [good, bad], 0.5).Should().Be(1);
		runs.Output.ToString().Should().Contain("FAIL: the mean pass rate fell by 100% in bad");
		runs.Output.GetStringBuilder().Clear();
		runs.Cli().Compare(good, [bad, good], 1.0).Should().Be(0);
	}

	[Test]
	public async Task A_candidate_with_nothing_in_common_or_no_candidate_is_a_usage_error()
	{
		using var runs = new Runs();
		var good = await runs.Make("good", true);

		runs.Cli().Compare(good, [], null).Should().Be(2);
		runs.Cli().Compare(good, [Path.Combine(runs.Dir, "missing")], null).Should().Be(2);
	}

	[Test]
	public async Task A_trend_lists_runs_in_order_with_the_change_and_the_cost()
	{
		using var runs = new Runs();
		await runs.Make("20260101-000000", true, 0.5);
		await runs.Make("20260102-000000", false, 0.25);

		runs.Cli().Trend([Path.Combine(runs.Dir, "runs")]).Should().Be(0);

		var lines = runs.Output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
		lines[1].Should().StartWith("20260101-000000").And.Contain("100%").And.Contain("$1.0000");
		lines[2].Should().StartWith("20260102-000000").And.Contain("0%").And.Contain("-100.0%").And.Contain("$0.5000");
		lines[3].Should().Contain("2 runs: pass rate 100% -> 0% (-100.0%)");
	}

	[Test]
	public async Task A_trend_takes_a_glob_and_keeps_explicit_order_between_arguments()
	{
		using var runs = new Runs();
		var a = await runs.Make("2026-a", true);
		await runs.Make("2026-b", false);
		await runs.Make("other", true);

		runs.Cli().Trend([Path.Combine(runs.Dir, "runs", "2026-*"), Path.Combine(runs.Dir, "runs", "other")]).Should().Be(0);
		var lines = runs.Output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
		lines.Skip(1).Take(3).Select(l => l.Split(' ')[0]).Should().Equal("2026-a", "2026-b", "other");
		a.Should().NotBeNull();
	}

	[Test]
	public async Task A_trend_marks_estimated_costs_and_runs_that_priced_only_some_trials()
	{
		using var runs = new Runs();
		var estimated = await runs.Make("a", true, 0.1, estimated: true);
		var none = await runs.Make("b", true);

		runs.Cli().Trend([estimated, none]).Should().Be(0);

		var text = runs.Output.ToString();
		text.Should().Contain("$0.2000 (estimated)");
		text.Should().Contain("n/a");
	}

	[Test]
	public async Task A_trend_says_how_many_trials_were_priced_when_only_some_were()
	{
		using var runs = new Runs();
		var partial = await runs.Make("a", true, 0.5, onlyFirstPriced: true);

		runs.Cli().Trend([partial]).Should().Be(0);

		runs.Output.ToString().Should().Contain("$0.5000 (1/2 trials priced)");
	}

	[Test]
	public void A_trend_with_nothing_to_show_or_an_unreadable_run_is_a_usage_error()
	{
		using var runs = new Runs();
		Directory.CreateDirectory(Path.Combine(runs.Dir, "empty"));

		runs.Cli().Trend([Path.Combine(runs.Dir, "empty")]).Should().Be(2);
		runs.Error.ToString().Should().Contain("no runs found");
		runs.Cli().Trend([Path.Combine(runs.Dir, "nope")]).Should().Be(2);
		runs.Cli().Trend([Path.Combine(runs.Dir, "nope", "*")]).Should().Be(2);
	}
}
