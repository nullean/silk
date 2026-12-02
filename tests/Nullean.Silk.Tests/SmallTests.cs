using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Judging;
using Nullean.Silk.Reporting;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class EnvRefsTests
{
	private static string? Env(string name) => name switch
	{
		"A" => "alpha",
		"EMPTY" => "",
		_ => null
	};

	[Test]
	public void A_whole_value_reference_resolves() => EnvRefs.Resolve("env:A", Env).Should().Be("alpha");

	[Test]
	public void A_reference_inside_text_resolves() => EnvRefs.Resolve("Bearer env:A!", Env).Should().Be("Bearer alpha!");

	[Test]
	public void Text_with_no_reference_is_untouched() => EnvRefs.Resolve("https://example.test/path", Env).Should().Be("https://example.test/path");

	[Test]
	public void The_word_env_inside_another_word_is_not_a_reference() => EnvRefs.Resolve("preenv:A", Env).Should().Be("preenv:A");

	[Test]
	[Arguments("env:NOPE")]
	[Arguments("env:EMPTY")]
	public void An_unset_or_empty_variable_is_an_error_naming_it(string value) =>
		((Action)(() => EnvRefs.Resolve(value, Env))).Should().Throw<InvalidOperationException>().WithMessage("*is not set*");
}

public class ClaudeMcpConfigTests
{
	[Test]
	public void A_stdio_server_renders_with_its_command_args_and_env()
	{
		var server = new ResolvedMcpServer(
			"echo",
			"stdio",
			null,
			"/bin/echo-mcp",
			["--x"],
			new Dictionary<string, string>(),
			new Dictionary<string, string> { ["K"] = "v" }
		);

		var json = JsonNode.Parse(ClaudeMcpConfig.Render([server]))!["mcpServers"]!["echo"]!;

		json["type"]!.GetValue<string>().Should().Be("stdio");
		json["command"]!.GetValue<string>().Should().Be("/bin/echo-mcp");
		json["args"]![0]!.GetValue<string>().Should().Be("--x");
		json["env"]!["K"]!.GetValue<string>().Should().Be("v");
	}

	[Test]
	public void An_http_server_renders_with_its_url_and_headers()
	{
		var server = new ResolvedMcpServer(
			"es",
			"http",
			"https://x/mcp",
			null,
			[],
			new Dictionary<string, string> { ["Authorization"] = "Bearer t" },
			new Dictionary<string, string>()
		);

		var json = JsonNode.Parse(ClaudeMcpConfig.Render([server]))!["mcpServers"]!["es"]!;

		json["url"]!.GetValue<string>().Should().Be("https://x/mcp");
		json["headers"]!["Authorization"]!.GetValue<string>().Should().Be("Bearer t");
	}

	[Test]
	public void A_server_never_prints_its_credentials()
	{
		var server = new ResolvedMcpServer(
			"es",
			"http",
			"https://x",
			null,
			[],
			new Dictionary<string, string> { ["Authorization"] = "Bearer s3cret" },
			new Dictionary<string, string>()
		);

		server.ToString().Should().Be("es");
		$"{server}".Should().NotContain("s3cret");
	}

	[Test]
	public void The_written_file_is_readable_only_by_its_owner()
	{
		if (OperatingSystem.IsWindows())
			return;
		var directory = Directory.CreateTempSubdirectory("silk-mcp-");
		try
		{
			var path = ClaudeMcpConfig.Write(directory.FullName, []);

			File.GetUnixFileMode(path).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
		finally
		{
			directory.Delete(true);
		}
	}
}

public class ReportTests
{
	private static ScenarioResult Result(bool judgePass, params string[] violations) =>
		new("scn", "the prompt", Run([Call("shout", "echo")], new Usage(8, 132, 70542, 0.0754, 3, null)), new Verdict(judgePass, "because"), violations);

	private static ScenarioResult Ruled(params CriterionResult[] rulings) =>
		new("scn", "the prompt", Run([]), new Verdict(rulings.All(r => r.Outcome == CriterionOutcome.Pass), "x", rulings), []);

	[Test]
	public void A_violation_fails_a_scenario_the_judge_passed() => Result(true, "never called required tool 'x'").Pass.Should().BeFalse();

	[Test]
	public void A_scenario_passes_only_when_the_judge_passes_and_nothing_is_violated()
	{
		Result(true).Pass.Should().BeTrue();
		Result(false).Pass.Should().BeFalse();
	}

	[Test]
	public void The_report_marks_each_scenario_and_counts_the_passes()
	{
		var report = Report.Render("suite", "claude", [Result(true), Result(false)]);

		report.Should().Contain("1/2 scenarios passed with claude").And.Contain("## ✓ scn").And.Contain("## ✗ scn");
	}

	[Test]
	public void The_report_lists_each_criterion_with_its_ruling_and_evidence_and_flags_a_quote_that_is_not_in_the_transcript()
	{
		var report = Report.Render(
			"suite",
			"claude",
			[
				Ruled(
					new CriterionResult(1, "reports SILK", CriterionOutcome.Pass, "SILK", true),
					new CriterionResult(2, "no guessing", CriterionOutcome.Fail, "made it up", false),
					new CriterionResult(3, "needs more", CriterionOutcome.Unknown, "NONE", true)
				)
			]
		);

		report
			.Should()
			.Contain("- ✓ reports SILK")
			.And
			.Contain("evidence: \"SILK\"")
			.And
			.Contain("- ✗ no guessing")
			.And
			.Contain("\"made it up\" (not found in the transcript)")
			.And
			.Contain("- ? needs more");
	}

	[Test]
	public void The_report_shows_agent_warnings()
	{
		var run = Run([]) with { Warnings = ["approval policy fell back", "second"] };
		var report = Report.Render("suite", "codex", [new ScenarioResult("scn", "p", run, new Verdict(true, "x"), [])]);

		report.Should().Contain("**Agent warnings:** approval policy fell back | second");
	}

	[Test]
	public void The_report_shows_tool_calls_violations_usage_and_the_answer()
	{
		var report = Report.Render("suite", "claude", [Result(true, "called forbidden tool 'd'")]);

		report
			.Should()
			.Contain("**Tool calls:** echo/shout")
			.And
			.Contain("called forbidden tool 'd'")
			.And
			.Contain("3 turns, 8 in, 70542 cached, 132 out, $0.0754")
			.And
			.Contain("> the answer");
	}
}
