using AwesomeAssertions;
using Nullean.Silk.Judging;
using Nullean.Silk.Reporting;
using Nullean.Silk.Scoring;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class ArmSignalTests
{
	private static ScenarioResult Trial(string scenario, params (string Criterion, CriterionOutcome Outcome)[] criteria) =>
		new(
			scenario,
			"p",
			Run([]),
			new Verdict(
				criteria.All(c => c.Outcome == CriterionOutcome.Pass),
				"r",
				[.. criteria.Select((c, i) => new CriterionResult(i + 1, c.Criterion, c.Outcome, "", true))]
			),
			[]
		);

	private const CriterionOutcome P = CriterionOutcome.Pass;
	private const CriterionOutcome F = CriterionOutcome.Fail;

	[Test]
	public void A_criterion_that_passes_in_both_arms_is_listed_and_one_that_differs_is_not() =>
		ArmSignal
			.PassedInBoth([Trial("s", ("polite", P), ("uses the skill", P))], [Trial("s", ("polite", P), ("uses the skill", F))])
			.Should()
			.Equal("s: polite");

	[Test]
	public void One_failing_trial_in_either_arm_keeps_a_criterion_out()
	{
		ArmSignal.PassedInBoth([Trial("s", ("c", P)), Trial("s", ("c", F))], [Trial("s", ("c", P))]).Should().BeEmpty();
		ArmSignal.PassedInBoth([Trial("s", ("c", P))], [Trial("s", ("c", P)), Trial("s", ("c", F))]).Should().BeEmpty();
	}

	[Test]
	public void Unknown_does_not_count_as_passing() =>
		ArmSignal.PassedInBoth([Trial("s", ("c", CriterionOutcome.Unknown))], [Trial("s", ("c", P))]).Should().BeEmpty();

	[Test]
	public void The_same_criterion_text_in_two_scenarios_is_told_apart_and_a_criterion_only_one_arm_has_is_ignored()
	{
		ArmSignal.PassedInBoth([Trial("a", ("c", P)), Trial("b", ("c", F))], [Trial("a", ("c", P)), Trial("b", ("c", P))]).Should().Equal("a: c");
		ArmSignal.PassedInBoth([Trial("s", ("only first", P))], [Trial("s", ("only second", P))]).Should().BeEmpty();
	}

	[Test]
	public void A_trial_without_a_per_criterion_verdict_contributes_nothing_so_nothing_is_listed()
	{
		var plain = new ScenarioResult("s", "p", Run([]), new Verdict(true, "ok"), []);

		ArmSignal.PassedInBoth([plain], [plain]).Should().BeEmpty();
	}
}

public class ArmSignalCommandTests
{
	private sealed class AllPass : IJudge
	{
		public Task<Verdict> GradeAsync(JudgeRequest request, Nullean.Silk.Transcripts.Transcript transcript, CancellationToken cancellationToken) =>
			Task.FromResult(new Verdict(true, "ok", [.. request.Criteria.Select((c, i) => new CriterionResult(i + 1, c, CriterionOutcome.Pass, "", true))]));
	}

	[Test]
	public async Task A_two_arm_run_lists_the_criteria_that_passed_in_both_arms()
	{
		using var dir = new TempDir();
		var skill = Path.Combine(dir.Path, "skills", "a");
		Directory.CreateDirectory(skill);
		File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: a\n---\n");
		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(
			suite,
			"name: s\narms:\n  with: {skills: [skills/a]}\n  without: {skills: []}\nscenarios:\n  - id: x\n    prompt: p\n    rubric:\n      - is polite\n"
		);
		var output = new StringWriter();
		var cli = new Nullean.Silk.Cli.SilkCli(
			output,
			new StringWriter(),
			dir.Path,
			_ => null,
			n => n == "fake" ? new FakeAgent(_ => Run([]), ".fake/skills") : null,
			_ => new AllPass()
		);

		await cli.RunAsync(
			suite,
			"fake",
			null,
			Path.Combine(dir.Path, "out"),
			new Nullean.Silk.Cli.JudgeChoice("cli", null, null),
			null,
			CancellationToken.None
		);

		output.ToString().Should().Contain("say nothing about the difference").And.Contain("x: is polite");
	}
}
