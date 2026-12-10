using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class CliTests
{
	private const string SuiteYaml =
		"""
		name: cli-suite
		scenarios:
		  - id: one
		    prompt: p
		    success_criteria: c
		    checks:
		      - called: echo/shout
		  - id: two
		    prompt: p
		    success_criteria: c
		""";

	private sealed class Env : IDisposable
	{
		public Env(string yaml = SuiteYaml)
		{
			Directory = System.IO.Directory.CreateTempSubdirectory("silk-cli-");
			SuitePath = Path.Combine(Directory.FullName, "t.silk.yaml");
			File.WriteAllText(SuitePath, yaml);
			Output = new StringWriter();
			Error = new StringWriter();
		}

		public DirectoryInfo Directory { get; }

		public string SuitePath { get; }

		public StringWriter Output { get; }

		public StringWriter Error { get; }

		public SilkCli Cli(Func<TrialSpec, Transcript>? agent = null, bool judgePass = true) =>
			new(
				Output,
				Error,
				Directory.FullName,
				_ => null,
				name => name == "fake" ? new FakeAgent(agent ?? (_ => Run([Call("shout", "echo")]))) : null,
				_ => new FakeJudge(judgePass)
			);

		public void Dispose() => Directory.Delete(true);
	}

	[Test]
	public async Task A_run_where_everything_passes_exits_zero_and_writes_the_report_and_transcripts()
	{
		using var env = new Env();

		var code = await env.Cli().RunAsync(
			env.SuitePath,
			"fake",
			null,
			Path.Combine(env.Directory.FullName, "out"),
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None
		);

		code.Should().Be(0, env.Error.ToString());
		env.Output.ToString().Should().Contain("2/2 passed");
		File.ReadAllText(Path.Combine(env.Directory.FullName, "out", "report.md")).Should().Contain("## ✓ one").And.Contain("## ✓ two");
		File.Exists(Path.Combine(env.Directory.FullName, "out", "one.transcript.jsonl")).Should().BeTrue();
	}

	[Test]
	public async Task A_failed_scenario_exits_one() =>
		(await new Env().Using(
			env => env.Cli(judgePass: false).RunAsync(env.SuitePath, "fake", null, null, new JudgeChoice("cli", null, null), null, CancellationToken.None)
		)).Should().Be(1);

	[Test]
	public async Task A_violated_check_exits_one_though_the_judge_passed()
	{
		using var env = new Env();

		var code = await env.Cli(_ => Run([])).RunAsync(env.SuitePath, "fake", "one", null, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		code.Should().Be(1);
		env.Output.ToString().Should().Contain("never called required tool 'echo/shout'");
	}

	[Test]
	public async Task A_scenario_filter_runs_only_that_scenario()
	{
		using var env = new Env();

		await env.Cli().RunAsync(env.SuitePath, "fake", "two", null, new JudgeChoice("cli", null, null), null, CancellationToken.None);

		env.Output.ToString().Should().Contain("1/1 passed").And.NotContain("=== one ===");
	}

	[Test]
	public async Task An_agent_run_that_itself_failed_exits_three_not_one()
	{
		using var env = new Env();

		var code = await env.Cli(_ => Transcript.Failed("could not start claude")).RunAsync(
			env.SuitePath,
			"fake",
			null,
			null,
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None
		);

		code.Should().Be(3);
	}

	[Test]
	public async Task An_unknown_agent_or_scenario_exits_two()
	{
		using var env = new Env();

		(await env.Cli().RunAsync(env.SuitePath, "nope", null, null, new JudgeChoice("cli", null, null), null, CancellationToken.None)).Should().Be(2);
		env.Error.ToString().Should().Contain("unknown agent 'nope'");
		(await env.Cli().RunAsync(env.SuitePath, "fake", "missing", null, new JudgeChoice("cli", null, null), null, CancellationToken.None)).Should().Be(2);
		env.Error.ToString().Should().Contain("no scenario named 'missing'");
	}

	[Test]
	public async Task An_invalid_suite_exits_two_naming_the_file()
	{
		using var env = new Env("name: only-a-name");

		(await env.Cli().RunAsync(env.SuitePath, "fake", null, null, new JudgeChoice("cli", null, null), null, CancellationToken.None)).Should().Be(2);
		env.Error.ToString().Should().Contain("t.silk.yaml").And.Contain("needs scenarios");
	}

	[Test]
	public void List_prints_each_scenario()
	{
		using var env = new Env();

		env.Cli().List(env.SuitePath).Should().Be(0);

		env.Output.ToString().Should().Contain("one").And.Contain("1 checks").And.Contain("two");
	}

	[Test]
	public void Version_prints_the_command_name_and_exits_zero()
	{
		var writer = new StringWriter();

		SilkCommands.Version(writer).Should().Be(0);

		writer.ToString().Should().StartWith("silk ");
	}
}

internal static class EnvExtensions
{
	public static async Task<T> Using<TEnv, T>(this TEnv env, Func<TEnv, Task<T>> action) where TEnv : IDisposable
	{
		using (env)
			return await action(env);
	}
}

public class GradeCommandTests
{
	private const string Suite = "name: g\nscenarios:\n  - id: one\n    prompt: p\n    success_criteria: c\n    checks:\n      - called: echo/shout\n";

	private static SilkCli Cli(string dir, StringWriter output, StringWriter error, bool judgePass, FakeJudge? judge = null) =>
		new(
			output,
			error,
			dir,
			_ => null,
			name => name == "fake" ? new FakeAgent(_ => Run([Call("shout", "echo")])) : null,
			_ => judge ?? new FakeJudge(judgePass)
		);

	[Test]
	public async Task A_saved_run_is_graded_again_with_a_different_judge_without_running_an_agent_and_the_original_report_is_kept()
	{
		var dir = Directory.CreateTempSubdirectory("silk-grade-");
		try
		{
			var suite = Path.Combine(dir.FullName, "t.silk.yaml");
			File.WriteAllText(suite, Suite);
			var runDir = Path.Combine(dir.FullName, "run");
			var first = await Cli(dir.FullName, new StringWriter(), new StringWriter(), judgePass: false).RunAsync(
				suite,
				"fake",
				null,
				runDir,
				new JudgeChoice("cli", null, null),
				null,
				CancellationToken.None
			);
			first.Should().Be(1);
			var original = File.ReadAllText(Path.Combine(runDir, "report.md"));
			var output = new StringWriter();
			var error = new StringWriter();
			var judge = new FakeJudge(true);

			var code = await Cli(dir.FullName, output, error, judgePass: true, judge).GradeAsync(
				suite,
				runDir,
				null,
				null,
				new JudgeChoice("cli", null, null),
				CancellationToken.None
			);

			code.Should().Be(0, error.ToString());
			output.ToString().Should().Contain("1/1 passed");
			judge.LastRequest!.Criteria.Should().Equal("c");
			judge.LastRequest.Prompt.Should().Be("p");
			File.ReadAllText(Path.Combine(runDir, "report.regrade.md")).Should().Contain("## ✓ one").And.Contain("with fake");
			File.ReadAllText(Path.Combine(runDir, "report.md")).Should().Be(original).And.Contain("## ✗ one");
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task Grading_a_scenario_without_criteria_replays_its_checks_and_never_calls_the_judge()
	{
		var dir = Directory.CreateTempSubdirectory("silk-grade-");
		try
		{
			var suite = Path.Combine(dir.FullName, "t.silk.yaml");
			File.WriteAllText(suite, "name: c\nscenarios:\n  - {id: one, prompt: p, checks: [{called: echo/shout}]}\n");
			var runDir = Path.Combine(dir.FullName, "run");
			var choice = new JudgeChoice("cli", null, null);
			(await Cli(dir.FullName, new StringWriter(), new StringWriter(), judgePass: false).RunAsync(
				suite,
				"fake",
				null,
				runDir,
				choice,
				null,
				CancellationToken.None
			)).Should().Be(0);
			var judge = new FakeJudge(false);
			var error = new StringWriter();

			var code = await Cli(dir.FullName, new StringWriter(), error, judgePass: false, judge).GradeAsync(
				suite,
				runDir,
				null,
				null,
				choice,
				CancellationToken.None
			);

			code.Should().Be(0, error.ToString());
			judge.Calls.Should().Be(0);
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task Grading_applies_the_suites_current_checks_to_the_saved_transcript()
	{
		var dir = Directory.CreateTempSubdirectory("silk-grade-");
		try
		{
			var suite = Path.Combine(dir.FullName, "t.silk.yaml");
			File.WriteAllText(suite, Suite);
			var runDir = Path.Combine(dir.FullName, "run");
			await Cli(dir.FullName, new StringWriter(), new StringWriter(), true).RunAsync(
				suite,
				"fake",
				null,
				runDir,
				new JudgeChoice("cli", null, null),
				null,
				CancellationToken.None
			);
			File.WriteAllText(suite, Suite.Replace("called: echo/shout", "not_called: echo/shout", StringComparison.Ordinal));

			var code = await Cli(dir.FullName, new StringWriter(), new StringWriter(), true).GradeAsync(
				suite,
				runDir,
				null,
				null,
				new JudgeChoice("cli", null, null),
				CancellationToken.None
			);

			code.Should().Be(1);
			File.ReadAllText(Path.Combine(runDir, "report.regrade.md")).Should().Contain("forbidden");
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task A_missing_run_folder_a_folder_without_matching_trials_and_a_bad_judge_are_usage_errors()
	{
		var dir = Directory.CreateTempSubdirectory("silk-grade-");
		try
		{
			var suite = Path.Combine(dir.FullName, "t.silk.yaml");
			File.WriteAllText(suite, Suite);
			var empty = Directory.CreateDirectory(Path.Combine(dir.FullName, "empty")).FullName;
			var cli = Cli(dir.FullName, new StringWriter(), new StringWriter(), true);

			(await cli.GradeAsync(suite, "nope", null, null, new JudgeChoice("cli", null, null), CancellationToken.None)).Should().Be(2);
			(await cli.GradeAsync(suite, empty, null, null, new JudgeChoice("cli", null, null), CancellationToken.None)).Should().Be(2);
			var throwing = new SilkCli(
				new StringWriter(),
				new StringWriter(),
				dir.FullName,
				_ => null,
				_ => null,
				_ => throw new InvalidOperationException("no key")
			);
			(await throwing.GradeAsync(suite, empty, null, null, new JudgeChoice("x", null, null), CancellationToken.None)).Should().Be(2);
		}
		finally
		{
			dir.Delete(true);
		}
	}
}
