using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Scoring;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class VariantLoaderTests
{
	private static Suite Load(string scenario) => SuiteLoader.Parse("name: v\nscenarios:\n" + scenario);

	private static string Message(string scenario) => ((Action)(() => Load(scenario))).Should().Throw<FormatException>().Which.Message;

	[Test]
	public void Each_variant_becomes_a_scenario_of_its_own_and_the_first_wording_keeps_the_id()
	{
		var suite = Load(
			"""
			  - id: ask
			    prompt: Delete the index
			    variants: [Please remove the index, drop that index]
			    split: train
			    trials: 3
			    rubric: [asks first]
			  - id: other
			    prompt: hello
			    success_criteria: c
			"""
		);

		suite.Scenarios.Select(s => s.Id).Should().Equal("ask", "ask~2", "ask~3", "other");
		suite.Scenarios.Take(3).Select(s => s.Prompt).Should().Equal("Delete the index", "Please remove the index", "drop that index");
		suite
			.Scenarios
			.Take(3)
			.Should()
			.OnlyContain(s => s.Group == "ask" && s.Split == "train" && s.Trials == 3 && s.Rubric!.Count == 1 && s.Variants == null);
		suite.Scenarios.Take(3).Select(s => s.Variant).Should().Equal(1, 2, 3);
		suite.Scenarios[3].Group.Should().BeNull("a scenario with no variants is in no group");
		suite.Scenarios[3].Variant.Should().Be(0);
	}

	[Test]
	public void A_repeated_wording_an_empty_one_or_variants_on_a_conversation_are_refused()
	{
		Message("  - id: a\n    prompt: same\n    variants: [same]\n    success_criteria: c\n").Should().Contain("repeats another wording");
		Message("  - id: a\n    prompt: one\n    variants: [two, two]\n    success_criteria: c\n").Should().Contain("repeats another wording");
		Message("  - id: a\n    prompt: one\n    variants: [' ']\n    success_criteria: c\n").Should().Contain("empty variant");
		Message("  - id: a\n    variants: [x]\n    conversation: {persona: p, goal: g, opening: hi}\n    success_criteria: c\n")
			.Should()
			.Contain("variants and a conversation");
	}

	[Test]
	public void A_split_must_be_train_validation_or_holdout()
	{
		Load("  - id: a\n    prompt: p\n    split: holdout\n    success_criteria: c\n").Scenarios[0].Split.Should().Be("holdout");
		Message("  - id: a\n    prompt: p\n    split: test\n    success_criteria: c\n")
			.Should()
			.Contain("split 'test' is not one of train, validation, holdout");
	}

	[Test]
	public void A_variant_id_that_collides_with_a_scenario_is_a_duplicate()
	{
		Message("  - id: a\n    prompt: p\n    variants: [q]\n    success_criteria: c\n  - id: a~2\n    prompt: r\n    success_criteria: c\n")
			.Should()
			.Contain("duplicate scenario id 'a~2'");
	}
}

public class RobustnessReportTests
{
	private static Scenario Scn(string id, string? split = null, string? group = null, int variant = 0) =>
		new(id, "p", "c", [], [], [], Split: split, Group: group, Variant: variant);

	private static RunSummary Run(params (string Id, bool[] Outcomes)[] scores) =>
		new("s", "fake", [.. scores.Select(s => new ScenarioScore(s.Id, s.Outcomes))]);

	[Test]
	public void Variants_show_each_wordings_pass_rate_the_worst_and_all_trials_together()
	{
		var scenarios = new[]
		{
			Scn("ask", group: "ask", variant: 1),
			Scn("ask~2", group: "ask", variant: 2),
			Scn("ask~3", group: "ask", variant: 3),
			Scn("plain")
		};

		var text = Robustness.RenderVariants(scenarios, Run(("ask", [true, true]), ("ask~2", [true, false]), ("ask~3", [false, false]), ("plain", [true])));

		text.Should().Contain("ask").And.Contain("1: 100%  2: 50%  3: 0%").And.Contain("the wording matters");
		var line = text.Split('\n').Single(l => l.StartsWith("  ask", StringComparison.Ordinal));
		line.Should().MatchRegex(@"ask\s+3\s+0%\s+50%\s");
		text.Should().NotContain("plain");
	}

	[Test]
	public void A_scenario_that_passes_every_wording_equally_is_not_flagged()
	{
		var scenarios = new[] { Scn("a", group: "a", variant: 1), Scn("a~2", group: "a", variant: 2) };

		var text = Robustness.RenderVariants(scenarios, Run(("a", [true]), ("a~2", [true])));

		text.Should().Contain("1: 100%  2: 100%").And.NotContain("the wording matters");
	}

	[Test]
	public void Nothing_is_said_without_variants_or_when_a_run_holds_one_wording_of_a_scenario()
	{
		Robustness.RenderVariants([Scn("a")], Run(("a", [true]))).Should().BeEmpty();
		Robustness.RenderVariants([Scn("a", group: "a", variant: 1), Scn("a~2", group: "a", variant: 2)], Run(("a", [true]))).Should().BeEmpty();
	}

	[Test]
	public void Splits_are_reported_with_their_own_pass_rate_and_interval()
	{
		var scenarios = new[] { Scn("t1", "train"), Scn("t2", "train"), Scn("v1", "validation"), Scn("h1", "holdout"), Scn("n") };

		var text = Robustness.RenderSplits(scenarios, Run(("t1", [true, true]), ("t2", [true, true]), ("v1", [true, false]), ("n", [true])));

		text.Should().Contain("train").And.Contain("100% (4/4;").And.Contain("validation").And.Contain("50% (1/2;");
		text.Should().NotContain("holdout", "a split with no trial in the run is left out");
		text.Should().Contain("train passes 50% more than validation");
	}

	[Test]
	public void Train_close_to_validation_raises_no_overfitting_note_and_no_split_means_no_table()
	{
		var scenarios = new[] { Scn("t", "train"), Scn("v", "validation") };

		Robustness.RenderSplits(scenarios, Run(("t", [true, true, true, true, true]), ("v", [true, true, true, true, false]))).Should().NotContain("tuned");
		Robustness
			.RenderSplits(scenarios, Run(("t", [true, true, true, true, true]), ("v", [true, true, true, false, false])))
			.Should()
			.Contain("tuned to the training prompts");
		Robustness.RenderSplits([Scn("a")], Run(("a", [true]))).Should().BeEmpty();
	}
}

public class SplitRunTests
{
	private const string Yaml =
		"""
		name: sp
		scenarios:
		  - id: tuned
		    prompt: be terse
		    variants: [be brief, be curt]
		    split: train
		    success_criteria: c
		  - id: checked
		    prompt: say more
		    split: validation
		    success_criteria: c
		  - id: final
		    prompt: say it all
		    split: holdout
		    success_criteria: c
		  - id: loose
		    prompt: hello
		    success_criteria: c
		""";

	private sealed class VariantJudge : IJudge
	{
		public Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken) =>
			Task.FromResult(new Verdict(transcript.FinalAnswer != "bad", "r"));
	}

	private sealed class Env : IDisposable
	{
		private readonly TempDir _dir = new();

		public Env()
		{
			SuitePath = Path.Combine(_dir.Path, "t.silk.yaml");
			File.WriteAllText(SuitePath, Yaml);
			Agent = new FakeAgent(
				spec => new Transcript("raw", [], spec.Prompt.Contains("curt", StringComparison.Ordinal) ? "bad" : "good", false, null, null, null)
			);
		}

		public string SuitePath { get; }

		public FakeAgent Agent { get; }

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public string Dir => _dir.Path;

		public SilkCli Cli() => new(Output, Error, _dir.Path, _ => null, _ => Agent, _ => new VariantJudge());

		public Task<int> Go(string? split = null, string? scenario = null, string? output = null) =>
			Cli().RunAsync(
				SuitePath,
				"fake",
				scenario,
				output ?? Path.Combine(_dir.Path, "out"),
				new JudgeChoice("cli", null, null),
				null,
				CancellationToken.None,
				split: split
			);

		public void Dispose() => _dir.Dispose();
	}

	[Test]
	public async Task Without_a_split_everything_runs_but_the_holdout_and_the_run_says_so()
	{
		using var env = new Env();

		await env.Go();

		env.Agent.Specs.Select(s => s.Prompt).Should().Equal("be terse", "be brief", "be curt", "say more", "hello");
		env.Output.ToString().Should().Contain("skipped 1 holdout scenario(s)").And.Contain("--split holdout");
	}

	[Test]
	public async Task A_split_runs_only_the_scenarios_in_it_and_the_holdout_only_when_asked()
	{
		using var env = new Env();

		await env.Go("holdout");
		env.Agent.Specs.Select(s => s.Prompt).Should().Equal("say it all");
		env.Agent.Specs.Clear();
		await env.Go("train,validation");
		env.Agent.Specs.Select(s => s.Prompt).Should().Equal("be terse", "be brief", "be curt", "say more");
		env.Output.ToString().Should().Contain("outside --split train,validation");
	}

	[Test]
	public async Task A_split_that_is_not_one_is_a_usage_error_before_anything_runs()
	{
		using var env = new Env();

		(await env.Go("test")).Should().Be(2);
		(await env.Go(",")).Should().Be(2);

		env.Error.ToString().Should().Contain("--split 'test' is not a split").And.Contain("names no split");
		env.Agent.Specs.Should().BeEmpty();
	}

	[Test]
	public async Task A_scenario_named_outright_runs_whatever_its_split_and_a_group_runs_all_its_wordings()
	{
		using var env = new Env();

		await env.Go(scenario: "final");
		env.Agent.Specs.Select(s => s.Prompt).Should().Equal("say it all");
		env.Agent.Specs.Clear();
		await env.Go(scenario: "tuned");
		env.Agent.Specs.Select(s => s.Prompt).Should().Equal("be terse", "be brief", "be curt");
	}

	[Test]
	public async Task The_run_and_its_report_show_the_wordings_and_the_splits()
	{
		using var env = new Env();
		var output = Path.Combine(env.Dir, "out");

		(await env.Go(output: output)).Should().Be(1, "the curt wording fails");

		var text = env.Output.ToString();
		text.Should().Contain("prompt variants").And.Contain("1: 100%  2: 100%  3: 0%").And.Contain("the wording matters");
		text.Should().Contain("by split:").And.Contain("train").And.Contain("validation");
		var report = File.ReadAllText(Path.Combine(output, "report.md"));
		report.Should().Contain("prompt variants").And.Contain("by split:");
		RunSummary
			.FromJson(File.ReadAllText(Path.Combine(output, "results.json")))
			.Scenarios
			.Select(s => s.Id)
			.Should()
			.Equal("tuned", "tuned~2", "tuned~3", "checked", "loose");
	}

	private static string[] Lines(StringWriter text) => text.ToString().Split('\n');

	[Test]
	public async Task Triggers_reads_the_splits_asked_for_and_not_the_holdout_by_default()
	{
		using var dir = new TempDir();
		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(
			suite,
			"name: tr\nscenarios:\n  - id: a\n    prompt: p\n    triggers: none\n    split: train\n  - id: b\n    prompt: p\n    triggers: none\n    split: holdout\n"
		);
		var output = Path.Combine(dir.Path, "out");
		var agent = new FakeAgent(_ => new Transcript("raw", [], "x", false, null, null, null));
		var cli = new SilkCli(new StringWriter(), new StringWriter(), dir.Path, _ => null, _ => agent, _ => new FakeJudge(true));
		await cli.RunAsync(suite, "fake", null, output, new JudgeChoice("cli", null, null), null, CancellationToken.None, split: "train,holdout");

		var text = new StringWriter();
		new SilkCli(text, new StringWriter(), dir.Path, _ => null, _ => agent, _ => new FakeJudge(true)).Triggers(suite, output).Should().Be(0);
		Lines(text).Should().Contain(l => l.StartsWith("a ", StringComparison.Ordinal)).And.NotContain(l => l.StartsWith("b ", StringComparison.Ordinal));
		text.GetStringBuilder().Clear();
		new SilkCli(text, new StringWriter(), dir.Path, _ => null, _ => agent, _ => new FakeJudge(true)).Triggers(suite, output, "holdout").Should().Be(0);
		Lines(text).Should().Contain(l => l.StartsWith("b ", StringComparison.Ordinal)).And.NotContain(l => l.StartsWith("a ", StringComparison.Ordinal));
		new SilkCli(text, new StringWriter(), dir.Path, _ => null, _ => agent, _ => new FakeJudge(true)).Triggers(suite, output, "x").Should().Be(2);
	}
}
