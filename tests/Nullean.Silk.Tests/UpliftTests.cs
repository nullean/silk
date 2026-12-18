using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Judging;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class UpliftByActivationTests
{
	private static ToolCall Skill(string name) => new("i", null, "Skill", JsonNode.Parse($$"""{"skill":"{{name}}"}"""), null, false);

	private static ScenarioResult Trial(bool loaded, bool pass, string skill = "a") =>
		new("s", "p", Run(loaded ? [Skill(skill)] : []), new Verdict(pass, "r"), []);

	[Test]
	public void Trials_are_split_by_whether_one_of_the_arms_skills_loaded()
	{
		var split = UpliftByActivation.Compute([Trial(true, true), Trial(true, true), Trial(true, false), Trial(false, false), Trial(false, true)], ["a"]);

		split.Should().Be(new UpliftByActivation(3, 2, 2, 1));
		split!
			.Render()
			.Should()
			.Contain("skill loaded")
			.And
			.Contain("67% (2/3;")
			.And
			.Contain("skill not loaded")
			.And
			.Contain("50% (1/2;")
			.And
			.Contain("loaded minus not loaded: +17%");
	}

	[Test]
	public void A_skill_the_arm_did_not_give_does_not_count_as_loaded()
	{
		UpliftByActivation.Compute([Trial(true, true, "other"), Trial(false, false)], ["a"]).Should().Be(new UpliftByActivation(0, 0, 2, 1));
	}

	[Test]
	public void An_arm_with_no_skills_or_no_results_has_no_split()
	{
		UpliftByActivation.Compute([Trial(true, true)], []).Should().BeNull();
		UpliftByActivation.Compute([], ["a"]).Should().BeNull();
	}

	[Test]
	public void A_skill_that_never_loaded_or_always_did_says_why_there_is_nothing_to_compare()
	{
		UpliftByActivation.Compute([Trial(false, true)], ["a"])!
			.Render()
			.Should()
			.Contain("never loaded")
			.And
			.Contain("no trials")
			.And
			.NotContain("loaded minus");
		UpliftByActivation.Compute([Trial(true, true)], ["a"])!
			.Render()
			.Should()
			.Contain("loaded in every trial")
			.And
			.Contain("no trials")
			.And
			.NotContain("loaded minus");
	}

	[Test]
	public void The_report_carries_the_split_when_given_one()
	{
		var split = UpliftByActivation.Compute([Trial(true, true), Trial(false, false)], ["a"]);

		Report.Render("s", "fake", [Trial(true, true)], null, null, split).Should().Contain("pass rate by whether the skill loaded");
		Report.Render("s", "fake", [Trial(true, true)]).Should().NotContain("by whether the skill loaded");
	}
}

public class UpliftRunTests
{
	private sealed class ByAnswer : IJudge
	{
		public Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken) =>
			Task.FromResult(new Verdict(transcript.FinalAnswer == "good", "r"));
	}

	private static async Task<(int Code, string Output, string Report)> Go(string yaml, FakeAgent agent, string? skillFolder = null)
	{
		using var dir = new TempDir();
		if (skillFolder is not null)
		{
			Directory.CreateDirectory(Path.Combine(dir.Path, "skills", skillFolder));
			File.WriteAllText(Path.Combine(dir.Path, "skills", skillFolder, "SKILL.md"), $"---\nname: {skillFolder}\n---\n");
		}

		var suite = Path.Combine(dir.Path, "t.silk.yaml");
		File.WriteAllText(suite, yaml);
		var output = new StringWriter();
		var cli = new SilkCli(output, new StringWriter(), dir.Path, _ => null, _ => agent, _ => new ByAnswer());
		var folder = Path.Combine(dir.Path, "out");
		var code = await cli.RunAsync(suite, "fake", null, folder, new JudgeChoice("cli", null, null), 2, CancellationToken.None);
		var reports = Directory.GetFiles(folder, "report.md", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllText);
		return (code, output.ToString(), string.Join("\n----\n", reports));
	}

	[Test]
	public async Task A_server_switched_on_and_off_in_two_arms_is_compared_like_two_skill_arms()
	{
		const string Yaml =
			"""
			name: srv
			environment:
			  mcp:
			    docs: {command: docs-tool}
			arms:
			  with-server: {}
			  without-server: {mcp: {}}
			scenarios:
			  - id: lookup
			    prompt: find it
			    success_criteria: c
			  - id: other
			    prompt: find that
			    success_criteria: c
			""";
		var agent = new FakeAgent(spec => new Transcript("raw", [], spec.McpServers.Count > 0 ? "good" : "bad", false, null, null, null));

		var (code, output, _) = await Go(Yaml, agent);

		code.Should().Be(1, "the arm without the server fails");
		output
			.Should()
			.Contain("with-server: 4/4 passed")
			.And
			.Contain("without-server: 0/4 passed")
			.And
			.Contain("with-server vs without-server:")
			.And
			.Contain("-100.0%");
		agent.Specs.Count(s => s.McpServers.Count > 0).Should().Be(4);
	}

	[Test]
	public async Task A_skill_arm_prints_and_reports_the_split_and_an_arm_without_skills_does_not()
	{
		const string Yaml =
			"""
			name: sk
			arms:
			  with: {skills: [skills/a]}
			  without: {skills: []}
			scenarios:
			  - id: x
			    prompt: p
			    success_criteria: c
			""";
		var agent = new FakeAgent(
			spec => Directory.Exists(Path.Combine(spec.WorkingDirectory, ".fake", "skills", "a"))
				? new Transcript("raw", [new ToolCall("i", null, "Skill", JsonNode.Parse("""{"skill":"a"}"""), null, false)], "good", false, null, null, null)
				: new Transcript("raw", [], "bad", false, null, null, null),
			".fake/skills"
		);

		var (_, output, report) = await Go(Yaml, agent, "a");

		output
			.Split("##### arm without #####")[0]
			.Should()
			.Contain("pass rate by whether the skill loaded")
			.And
			.Contain("skill loaded")
			.And
			.Contain("100% (2/2;");
		output.Split("##### arm without #####")[1].Should().NotContain("by whether the skill loaded");
		report.Split("----")[0].Should().Contain("by whether the skill loaded");
		report.Split("----")[1].Should().NotContain("by whether the skill loaded");
	}
}
