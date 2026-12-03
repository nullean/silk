using System.Xml.Linq;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Judging;
using Nullean.Silk.Reporting;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

internal sealed class FixedJudge(Verdict verdict) : IJudge
{
	public Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken) => Task.FromResult(verdict);
}

public class JUnitReportTests
{
	private static readonly Verdict Pass = new(true, "ok", [new CriterionResult(1, "says hello", CriterionOutcome.Pass, "hello", true)]);

	private static ScenarioResult Result(
		string id,
		Verdict verdict,
		Transcript? transcript = null,
		IReadOnlyList<string>? structural = null,
		int trial = 1,
		IReadOnlyList<string>? outcome = null
	) => new(id, "prompt", transcript ?? Run([Call("shout", "echo")]), verdict, structural ?? [], trial, outcome);

	private static XElement Parse(string xml) => XDocument.Parse(xml).Root!;

	private static string Render(params ScenarioResult[] results) => JUnitReport.Render([new JUnitSuite("my-suite", "claude", null, results)]);

	[Test]
	public void A_passing_scenario_is_a_test_case_with_no_failure_and_the_totals_add_up()
	{
		var root = Parse(Render(Result("a", Pass), Result("b", Pass)));

		root.Name.LocalName.Should().Be("testsuites");
		root.Attribute("tests")!.Value.Should().Be("2");
		root.Attribute("failures")!.Value.Should().Be("0");
		root.Attribute("errors")!.Value.Should().Be("0");
		var cases = root.Descendants("testcase").ToList();
		cases.Select(c => c.Attribute("name")!.Value).Should().Equal("a", "b");
		cases.Should().OnlyContain(c => c.Element("failure") == null && c.Element("error") == null);
		cases[0].Attribute("classname")!.Value.Should().Be("my-suite");
		cases[0].Element("system-out")!.Value.Should().Contain("echo/shout").And.Contain("the answer");
	}

	[Test]
	public void A_failed_criterion_and_an_unknown_one_are_both_listed_in_one_failure_and_unknown_counts_as_failure()
	{
		var verdict = new Verdict(
			false,
			"mixed",
			[
				new CriterionResult(1, "is polite", CriterionOutcome.Pass, "", true),
				new CriterionResult(2, "gives the count", CriterionOutcome.Fail, "no number", true),
				new CriterionResult(3, "cites a source", CriterionOutcome.Unknown, "", true),
			]
		);

		var root = Parse(Render(Result("a", verdict)));

		root.Attribute("failures")!.Value.Should().Be("1");
		var failure = root.Descendants("failure").Single();
		failure.Attribute("type")!.Value.Should().Be("silk.rubric");
		failure.Attribute("message")!.Value.Should().Contain("rubric 2").And.Contain("gives the count");
		failure.Value.Should().Contain("Evidence: \"no number\"").And.Contain("rubric 3, unknown (does not pass): cites a source").And.NotContain("is polite");
	}

	[Test]
	public void An_unknown_only_verdict_is_a_failure_not_a_pass()
	{
		// the judge's own rule: unknown does not pass; JUnit must not turn it into a green test
		var verdict = new Verdict(false, "unsure", [new CriterionResult(1, "c", CriterionOutcome.Unknown, "", true)]);

		Parse(Render(Result("a", verdict))).Descendants("failure").Should().ContainSingle();
	}

	[Test]
	public void A_violated_check_outranks_the_rubric_in_the_failure_type_and_leads_the_message()
	{
		var verdict = new Verdict(false, "x", [new CriterionResult(1, "c", CriterionOutcome.Fail, "", true)]);

		var failure = Parse(Render(Result("a", verdict, structural: ["called es/read was not called"]))).Descendants("failure").Single();

		failure.Attribute("type")!.Value.Should().Be("silk.check");
		failure.Attribute("message")!.Value.Should().StartWith("check: called es/read was not called");
	}

	[Test]
	public void A_check_violation_fails_even_when_the_judge_passed_and_an_outcome_violation_has_its_own_type()
	{
		Parse(Render(Result("a", Pass, structural: ["max_turns exceeded"]))).Descendants("failure").Should().ContainSingle();
		var outcome = Parse(Render(Result("a", Pass, outcome: ["outcome ./check.sh exited 3"]))).Descendants("failure").Single();
		outcome.Attribute("type")!.Value.Should().Be("silk.outcome");
	}

	[Test]
	public void A_run_that_produced_no_answer_is_an_error_not_a_failure()
	{
		var failed = Transcript.Failed("could not start claude");
		var root = Parse(Render(Result("a", new Verdict(false, "no run"), failed)));

		root.Attribute("errors")!.Value.Should().Be("1");
		root.Attribute("failures")!.Value.Should().Be("0");
		var error = root.Descendants("error").Single();
		error.Attribute("type")!.Value.Should().Be("silk.run");
		error.Attribute("message")!.Value.Should().Contain("could not start claude");
		root.Descendants("failure").Should().BeEmpty();
	}

	[Test]
	public void Characters_xml_cannot_hold_are_replaced_so_the_file_still_parses()
	{
		var transcript = new Transcript("raw", [], "bell \u0007 and a lone \ud800 surrogate, a <tag> & \"quotes\" and an emoji 😀", false, null);

		var xml = Render(Result("a", new Verdict(false, "x\u0001y", [new CriterionResult(1, "c<>&", CriterionOutcome.Fail, "e\u0002", true)]), transcript));
		var root = Parse(xml); // throws when the XML is not well formed

		var text = root.Descendants("system-out").Single().Value;
		text.Should().Contain("<tag> & \"quotes\"").And.Contain("😀").And.NotContain("\u0007").And.Contain("�");
	}

	[Test]
	public void Several_trials_are_named_per_trial_and_each_arm_is_its_own_suite_with_an_arm_property()
	{
		var withSkill = new JUnitSuite("s", "claude", "with-skill", [Result("a", Pass, trial: 1), Result("a", new Verdict(false, "n"), trial: 2)]);
		var without = new JUnitSuite("s", "claude", "without-skill", [Result("a", Pass, trial: 1), Result("a", Pass, trial: 2)]);

		var root = Parse(JUnitReport.Render([withSkill, without]));

		root.Attribute("tests")!.Value.Should().Be("4");
		root.Attribute("failures")!.Value.Should().Be("1");
		var suites = root.Elements("testsuite").ToList();
		suites.Select(s => s.Attribute("name")!.Value).Should().Equal("s [with-skill]", "s [without-skill]");
		suites[0].Elements("testcase").Select(c => c.Attribute("name")!.Value).Should().Equal("a (trial 1)", "a (trial 2)");
		suites[0].Attribute("failures")!.Value.Should().Be("1");
		suites[1].Attribute("failures")!.Value.Should().Be("0");
		suites[0]
			.Descendants("property")
			.Select(p => (p.Attribute("name")!.Value, p.Attribute("value")!.Value))
			.Should()
			.Contain(("arm", "with-skill"))
			.And
			.Contain(("agent", "claude"));
	}

	[Test]
	public void Time_comes_from_the_reported_duration_and_is_zero_when_the_agent_reports_none()
	{
		var timed = Run([], new Usage(10, 20, null, 0.5, 3, TimeSpan.FromSeconds(12.5)));

		var root = Parse(Render(Result("a", Pass, timed), Result("b", Pass)));

		root.Descendants("testcase").Select(c => c.Attribute("time")!.Value).Should().Equal("12.500", "0.000");
		root.Attribute("time")!.Value.Should().Be("12.500");
		root.Descendants("system-out").First().Value.Should().Contain("3 turns").And.Contain("$0.5000");
	}
}

public class GitHubActionsTests
{
	private static ScenarioResult Failed(string id, int trial = 1, string criterion = "gives, the count: now") =>
		new(id, "p", Run([]), new Verdict(false, "x", [new CriterionResult(1, criterion, CriterionOutcome.Fail, "no", true)]), [], trial);

	private static ScenarioResult Passed(string id) => new(id, "p", Run([]), new Verdict(true, "ok"), []);

	[Test]
	[Arguments("true", true)]
	[Arguments("True", false)]
	[Arguments("1", false)]
	[Arguments("", false)]
	[Arguments(null, false)]
	public void Only_GITHUB_ACTIONS_equal_to_true_counts_as_running_there(string? value, bool expected) =>
		GitHubActions.IsActive(name => name == "GITHUB_ACTIONS" ? value : null).Should().Be(expected);

	[Test]
	public void One_error_per_failed_scenario_with_the_file_and_a_title_and_nothing_for_passes()
	{
		var commands = GitHubActions.Annotations("my-suite", null, _ => "suites/a.silk.yaml", [Passed("ok"), Failed("bad")]);

		commands.Should().ContainSingle();
		commands[0].Should().StartWith("::error file=suites/a.silk.yaml,title=silk my-suite%3A bad::");
		commands[0].Should().Contain("rubric 1, failed").And.Contain("Evidence: \"no\"");
		commands[0].Should().NotContain("\n");
	}

	[Test]
	public void Separators_and_percent_signs_are_escaped_so_a_title_or_message_cannot_break_the_command()
	{
		var commands = GitHubActions.Annotations("s,x", null, _ => "a,b:c.yaml", [Failed("100%", criterion: "50% of ::error things")]);

		commands[0].Should().StartWith("::error file=a%2Cb%3Ac.yaml,title=silk s%2Cx%3A 100%25::");
		commands[0].Should().Contain("50%25 of ::error things"); // data keeps its colons: only %, CR and LF are special there
		GitHubActions.EscapeData("a\r\nb%").Should().Be("a%0D%0Ab%25");
	}

	[Test]
	public void An_arm_and_a_trial_appear_in_the_title_and_without_a_file_the_property_is_left_off()
	{
		var commands = GitHubActions.Annotations("s", "with-skill", _ => null, [Failed("a", trial: 1), Failed("a", trial: 2)]);

		commands.Should().HaveCount(2);
		commands[1].Should().StartWith("::error title=silk s [with-skill]%3A a (trial 2)::");
	}

	[Test]
	public void Outside_GitHub_nothing_is_written_and_inside_the_annotations_go_to_output_and_the_report_to_the_summary()
	{
		using var dir = new TempDir();
		var summary = Path.Combine(dir.Path, "summary.md");
		var output = new StringWriter();
		var error = new StringWriter();

		GitHubActions.Publish(_ => null, output, error, ["::error ::x"], "# report").Should().BeFalse();
		output.ToString().Should().BeEmpty();
		File.Exists(summary).Should().BeFalse();

		string? Env(string n) => n switch
		{
			"GITHUB_ACTIONS" => "true",
			"GITHUB_STEP_SUMMARY" => summary,
			_ => null
		};

		GitHubActions.Publish(Env, output, error, ["::error ::x"], "# report").Should().BeTrue();
		GitHubActions.Publish(Env, output, error, [], "# second").Should().BeTrue();

		output.ToString().Should().Contain("::error ::x");
		File.ReadAllText(summary).Should().Contain("# report").And.Contain("# second"); // appended, not overwritten
	}

	[Test]
	public void A_report_over_the_summary_limit_is_cut_with_a_note_and_a_summary_that_cannot_be_written_does_not_throw()
	{
		using var dir = new TempDir();
		var summary = Path.Combine(dir.Path, "summary.md");

		string? Env(string n) => n switch
		{
			"GITHUB_ACTIONS" => "true",
			"GITHUB_STEP_SUMMARY" => summary,
			_ => null
		};

		GitHubActions.Publish(Env, new StringWriter(), new StringWriter(), [], new string('x', 3_000_000));

		new FileInfo(summary).Length.Should().BeLessThan(GitHubActions.MaxSummaryBytes + 1000);
		File.ReadAllText(summary).Should().Contain("cut to fit GitHub's step summary limit");

		var error = new StringWriter();

		string? Broken(string n) => n switch
		{
			"GITHUB_ACTIONS" => "true",
			"GITHUB_STEP_SUMMARY" => dir.Path,
			_ => null
		}; // a directory

		GitHubActions.Publish(Broken, new StringWriter(), error, [], "# r").Should().BeTrue();
		error.ToString().Should().Contain("could not append the report to the step summary");
	}

	[Test]
	public void The_suite_path_is_made_relative_to_the_workspace_with_forward_slashes_or_dropped_when_outside_it()
	{
		using var dir = new TempDir();

		string? Env(string n) => n == "GITHUB_WORKSPACE" ? dir.Path : null;

		GitHubActions.RelativeToWorkspace(Env, Path.Combine(dir.Path, "suites", "a.silk.yaml")).Should().Be("suites/a.silk.yaml");
		GitHubActions.RelativeToWorkspace(Env, Path.Combine(Path.GetTempPath(), "elsewhere", "a.silk.yaml")).Should().BeNull();
		GitHubActions.RelativeToWorkspace(_ => null, "/x/a.silk.yaml").Should().BeNull();
	}
}

public class CiOutputsCliTests
{
	private const string SuiteYaml =
		"""
		name: ci-suite
		scenarios:
		  - id: one
		    prompt: p
		    rubric:
		      - says hello
		  - id: two
		    prompt: p
		    success_criteria: c
		""";

	private sealed class Env : IDisposable
	{
		private readonly Dictionary<string, string> _variables = [];

		public Env()
		{
			Directory = System.IO.Directory.CreateTempSubdirectory("silk-ci-");
			SuitePath = Path.Combine(Directory.FullName, "t.silk.yaml");
			File.WriteAllText(SuitePath, SuiteYaml);
		}

		public DirectoryInfo Directory { get; }

		public string SuitePath { get; }

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public string Summary => Path.Combine(Directory.FullName, "summary.md");

		public Env InGitHub()
		{
			_variables["GITHUB_ACTIONS"] = "true";
			_variables["GITHUB_STEP_SUMMARY"] = Summary;
			_variables["GITHUB_WORKSPACE"] = Directory.FullName;
			return this;
		}

		public SilkCli Cli(Verdict verdict) =>
			new(
				Output,
				Error,
				Directory.FullName,
				n => _variables.GetValueOrDefault(n),
				n => n == "fake" ? new FakeAgent(_ => Run([Call("shout", "echo")])) : null,
				_ => new FixedJudge(verdict)
			);

		public void Dispose() => Directory.Delete(true);
	}

	private static readonly Verdict Unknown = new(false, "unsure", [new CriterionResult(1, "says hello", CriterionOutcome.Unknown, "", true)]);
	private static readonly Verdict Passing = new(true, "ok", [new CriterionResult(1, "says hello", CriterionOutcome.Pass, "hello", true)]);

	[Test]
	public async Task In_GitHub_actions_a_failed_run_emits_annotations_with_the_suite_file_and_writes_the_step_summary_without_any_flag()
	{
		using var env = new Env().InGitHub();

		var code = await env.Cli(Unknown).RunAsync(env.SuitePath, "fake", null, null, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		code.Should().Be(1);
		var lines = env.Output.ToString().Split('\n').Where(l => l.StartsWith("::error", StringComparison.Ordinal)).ToList();
		lines.Should().NotBeEmpty();
		lines.Should().OnlyContain(l => l.Contains("file=t.silk.yaml,title=silk ci-suite%3A", StringComparison.Ordinal));
		lines.Should().Contain(l => l.Contains("unknown (does not pass)", StringComparison.Ordinal));
		File.ReadAllText(env.Summary).Should().Contain("ci-suite").And.Contain("agentic eval report");
	}

	[Test]
	public async Task Outside_GitHub_actions_no_annotation_and_no_summary_appear_and_no_junit_file_unless_asked()
	{
		using var env = new Env();

		var code = await env.Cli(Passing).RunAsync(env.SuitePath, "fake", null, null, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		code.Should().Be(0);
		env.Output.ToString().Should().NotContain("::error").And.NotContain("JUnit");
		File.Exists(env.Summary).Should().BeFalse();
		System.IO.Directory.GetFiles(env.Directory.FullName, "*.xml", SearchOption.AllDirectories).Should().BeEmpty();
	}

	[Test]
	public async Task Junit_writes_a_file_in_a_folder_it_creates_and_the_exit_code_still_follows_the_verdicts()
	{
		using var env = new Env();
		var path = Path.Combine("out", "nested", "junit.xml");

		var code = await env.Cli(Unknown).RunAsync(
			env.SuitePath,
			"fake",
			null,
			null,
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None,
			junitPath: path
		);

		code.Should().Be(1);
		var root = XDocument.Load(Path.Combine(env.Directory.FullName, path)).Root!;
		root.Descendants("testcase").Select(c => c.Attribute("name")!.Value).Should().Equal("one", "two");
		root.Descendants("failure").Should().HaveCount(2); // the judge answered unknown for every scenario
		env.Output.ToString().Should().Contain("JUnit report:");
	}

	[Test]
	public async Task A_junit_path_that_cannot_be_written_exits_three_and_says_so()
	{
		using var env = new Env();
		var blocked = Path.Combine(env.Directory.FullName, "blocked");
		System.IO.Directory.CreateDirectory(blocked); // a directory where the file should go

		var code = await env.Cli(Passing).RunAsync(
			env.SuitePath,
			"fake",
			null,
			null,
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None,
			junitPath: blocked
		);

		code.Should().Be(3);
		env.Error.ToString().Should().Contain("could not write the JUnit report");
	}

	[Test]
	public async Task Grade_also_writes_junit_and_in_GitHub_actions_the_annotations_for_the_regraded_results()
	{
		using var env = new Env();
		var run = Path.Combine(env.Directory.FullName, "run");
		(await env.Cli(Passing).RunAsync(env.SuitePath, "fake", null, run, new JudgeChoice("cli", null, null), null, CancellationToken.None)).Should().Be(0);
		using var github = new Env().InGitHub();
		var junit = Path.Combine(github.Directory.FullName, "regrade.xml");

		var code = await github.Cli(Unknown).GradeAsync(env.SuitePath, run, null, null, new JudgeChoice("cli", null, null), CancellationToken.None, junit);

		code.Should().Be(1);
		XDocument.Load(junit).Root!.Descendants("failure").Should().NotBeEmpty();
		github.Output.ToString().Should().Contain("::error");
	}

	[Test]
	public async Task Grade_with_a_junit_path_that_cannot_be_written_exits_three_not_the_verdict_code()
	{
		using var env = new Env();
		var run = Path.Combine(env.Directory.FullName, "run");
		(await env.Cli(Passing).RunAsync(env.SuitePath, "fake", null, run, new JudgeChoice("cli", null, null), null, CancellationToken.None)).Should().Be(0);
		var blocked = Path.Combine(env.Directory.FullName, "blocked");
		System.IO.Directory.CreateDirectory(blocked);

		var code = await env.Cli(Passing).GradeAsync(env.SuitePath, run, null, null, new JudgeChoice("cli", null, null), CancellationToken.None, blocked);

		code.Should().Be(3);
		env.Error.ToString().Should().Contain("could not write the JUnit report");
	}
}
