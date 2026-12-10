using AwesomeAssertions;
using Nullean.Silk.Agents.Acp;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Cli;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class AgentModelRunnerTests
{
	// A fake agent CLI that records its arguments and replays a captured stream.
	private const string Fake = """
		#!/bin/sh
		printf '%s\n' "$@" > "$SILK_FAKE_DIR/args.txt"
		cat "$SILK_FAKE_DIR/stream.jsonl"
		""";

	private static async Task<string[]> ArgsOf(string binary, string fixture, string? model, Func<string, IAgentRunner> runner)
	{
		var fake = Directory.CreateTempSubdirectory("silk-fake-model-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = Path.Combine(fake.FullName, binary);
			File.WriteAllText(script, Fake);
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture(fixture));
			var spec = new TrialSpec(
				"say hi",
				work.FullName,
				[],
				7,
				TimeSpan.FromSeconds(30),
				new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName },
				Model: model
			);
			await runner(script).RunAsync(spec, CancellationToken.None);
			return File.ReadAllLines(Path.Combine(fake.FullName, "args.txt"));
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	private static Task<string[]> Claude(string? model) => ArgsOf("claude", "claude/shout.stream.jsonl", model, p => new ClaudeRunner(p));

	private static Task<string[]> Codex(string? model) => ArgsOf("codex", "codex/mcp-broken.stream.jsonl", model, p => new CodexRunner(p));

	private static Task<string[]> Cursor(string? model) => ArgsOf("cursor-agent", "cursor/mcp-broken.stream.jsonl", model, p => new CursorRunner(p));

	[Test]
	public async Task Claude_gets_the_model_as_a_flag_and_not_otherwise()
	{
		if (OperatingSystem.IsWindows())
			return;
		(await Claude("anthropic/claude-sonnet-4.6")).SkipWhile(a => a != "--model").Skip(1).First().Should().Be("anthropic/claude-sonnet-4.6");
		(await Claude(null)).Should().NotContain("--model");
	}

	[Test]
	public async Task Codex_gets_the_model_as_a_flag_and_not_otherwise()
	{
		if (OperatingSystem.IsWindows())
			return;
		var args = await Codex("gpt-5");
		args.SkipWhile(a => a != "--model").Skip(1).First().Should().Be("gpt-5");
		args.Last().Should().Be("say hi", "the prompt stays last, after every option");
		(await Codex(null)).Should().NotContain("--model");
	}

	[Test]
	public async Task Cursor_gets_the_model_as_a_flag_before_the_prompt_and_not_otherwise()
	{
		if (OperatingSystem.IsWindows())
			return;
		var args = await Cursor("sonnet-4-thinking");
		args.SkipWhile(a => a != "--model").Skip(1).First().Should().Be("sonnet-4-thinking");
		args.Last().Should().Be("say hi", "the prompt stays last, after every option");
		(await Cursor(null)).Should().NotContain("--model").And.EndWith("say hi");
	}

	[Test]
	public async Task An_acp_agent_fails_the_trial_rather_than_run_a_different_model()
	{
		var spec = new TrialSpec("p", Path.GetTempPath(), [], 3, TimeSpan.FromSeconds(1), new Dictionary<string, string>(), Model: "gpt-5");

		var transcript = await new AcpRunner("copilot", "silk-no-such-agent", ["--acp"]).RunAsync(spec, CancellationToken.None);

		transcript.RunFailed.Should().BeTrue();
		transcript.FailureReason.Should().Contain("cannot select a model").And.Contain("'copilot'").And.Contain("'gpt-5'");
	}
}

public class AgentModelSuiteTests
{
	[Test]
	public void A_suite_may_name_the_model_and_otherwise_has_none()
	{
		SuiteLoader
			.Parse("name: s\nmodel: anthropic/claude-sonnet-4.6\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}")
			.Model
			.Should()
			.Be("anthropic/claude-sonnet-4.6");
		SuiteLoader.Parse("name: s\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}").Model.Should().BeNull();
	}

	[Test]
	public void An_empty_model_is_a_format_error() =>
		((Action)(() => SuiteLoader.Parse("name: s\nmodel: ' '\nscenarios:\n  - {id: a, prompt: p, success_criteria: c}")))
			.Should()
			.Throw<FormatException>()
			.WithMessage("*model is empty*");

	private static async Task<(int Code, List<TrialSpec> Specs)> RunWith(string? suiteModel, string? flag)
	{
		var dir = Directory.CreateTempSubdirectory("silk-model-").FullName;
		try
		{
			var suite = Path.Combine(dir, "m.silk.yaml");
			File.WriteAllText(
				suite,
				$"name: m\n{(suiteModel is null ? "" : $"model: {suiteModel}\n")}scenarios:\n  - {{id: a, prompt: p, success_criteria: c}}\n"
			);
			var agent = new FakeAgent(_ => Run([Call("shout", "echo")]));
			var cli = new SilkCli(new StringWriter(), new StringWriter(), dir, _ => null, n => n == "fake" ? agent : null, _ => new FakeJudge(true));
			var code = await cli.RunAsync(
				suite,
				"fake",
				null,
				Path.Combine(dir, "run"),
				new JudgeChoice("cli", null, null),
				null,
				CancellationToken.None,
				agentModel: flag
			);
			return (code, agent.Specs);
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task The_trial_uses_the_suites_model() => (await RunWith("suite-model", null)).Specs.Single().Model.Should().Be("suite-model");

	[Test]
	public async Task The_option_overrides_the_suites_model() => (await RunWith("suite-model", "flag-model")).Specs.Single().Model.Should().Be("flag-model");

	[Test]
	public async Task Without_either_the_agent_keeps_its_own_default() => (await RunWith(null, null)).Specs.Single().Model.Should().BeNull();

	[Test]
	public async Task A_blank_option_is_a_usage_error_and_runs_nothing()
	{
		var (code, specs) = await RunWith("suite-model", " ");
		code.Should().Be(2);
		specs.Should().BeEmpty();
	}
}
