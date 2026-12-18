using AwesomeAssertions;
using Nullean.Silk.Agents;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Running;

namespace Nullean.Silk.Tests;

public class CodexConfigTests
{
	private static ResolvedMcpServer Http(string name = "es", Dictionary<string, string>? headers = null) =>
		new(name, "http", "https://x/mcp", null, [], headers ?? new Dictionary<string, string>(), new Dictionary<string, string>());

	[Test]
	public void A_header_secret_goes_in_the_environment_and_only_its_variable_name_in_the_overrides()
	{
		var config = CodexConfig.Build([Http(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer s3cret" })]);

		config.Environment.Should().Equal(new Dictionary<string, string> { ["SILK_MCP_ES_AUTHORIZATION"] = "Bearer s3cret" });
		string.Join("\n", config.Overrides).Should().NotContain("s3cret").And.Contain("env_http_headers={\"Authorization\" = \"SILK_MCP_ES_AUTHORIZATION\"}");
	}

	[Test]
	public void A_stdio_server_gets_command_args_and_env_with_toml_escaping()
	{
		var server = new ResolvedMcpServer(
			"echo",
			"stdio",
			null,
			"/bin/x \"y\"",
			["a\\b", "c"],
			new Dictionary<string, string>(),
			new Dictionary<string, string> { ["K"] = "v\n" }
		);

		var o = CodexConfig.Build([server]).Overrides;

		o.Should().Contain("mcp_servers.echo.command=\"/bin/x \\\"y\\\"\"");
		o.Should().Contain("mcp_servers.echo.args=[\"a\\\\b\", \"c\"]");
		o.Should().Contain("mcp_servers.echo.env={\"K\" = \"v\\n\"}");
	}

	[Test]
	public void Every_server_is_approved_outright()
	{
		CodexConfig
			.Build([Http("a"), Http("b")])
			.Overrides
			.Count(o => o.EndsWith(".default_tools_approval_mode=\"approve\"", StringComparison.Ordinal))
			.Should()
			.Be(2);
	}

	[Test]
	public void Sse_servers_and_unusable_names_are_refused()
	{
		var sse = new ResolvedMcpServer("s", "sse", "https://x", null, [], new Dictionary<string, string>(), new Dictionary<string, string>());
		var act1 = () => CodexConfig.Build([sse]);
		var act2 = () => CodexConfig.Build([Http("bad name")]);
		var act3 = () => CodexConfig.Build([Http("a.b")]);

		act1.Should().Throw<InvalidOperationException>().WithMessage("*sse*");
		act2.Should().Throw<InvalidOperationException>();
		act3.Should().Throw<InvalidOperationException>();
	}

	[Test]
	public void The_registry_knows_codex()
	{
		AgentRegistry.Names.Should().Contain("codex");
		AgentRegistry.Create("codex")!.Name.Should().Be("codex");
		AgentRegistry.Create("nope").Should().BeNull();
	}
}

/// <summary>Runs <see cref="CodexRunner"/> against a fake codex script that records how it was called and prints a real captured stream.</summary>
public class CodexRunnerTests
{
	private const string FakeCodex =
		"""
		#!/bin/sh
		printf '%s\n' "$@" > "$SILK_FAKE_DIR/args.txt"
		pwd > "$SILK_FAKE_DIR/cwd.txt"
		env > "$SILK_FAKE_DIR/env.txt"
		cat "$SILK_FAKE_DIR/stream.jsonl"
		cat "$SILK_FAKE_DIR/stderr.txt" >&2
		""";

	[Test]
	public async Task It_passes_the_documented_flags_keeps_the_secret_off_the_command_line_and_reads_stderr_for_failed_servers()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-codex-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = Path.Combine(fake.FullName, "codex");
			File.WriteAllText(script, FakeCodex);
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture("codex/mcp-broken.stream.jsonl"));
			File.WriteAllText(Path.Combine(fake.FullName, "stderr.txt"), Samples.Fixture("codex/mcp-broken.stderr.txt"));
			var server = new ResolvedMcpServer(
				"broken",
				"http",
				"https://x/mcp",
				null,
				[],
				new Dictionary<string, string> { ["Authorization"] = "Bearer s3cret" },
				new Dictionary<string, string>()
			);
			var spec = new TrialSpec(
				"say hi",
				work.FullName,
				[server],
				7,
				TimeSpan.FromSeconds(30),
				new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName }
			);

			var transcript = await new CodexRunner(script).RunAsync(spec, CancellationToken.None);

			transcript.RunFailed.Should().BeFalse(transcript.FailureReason);
			transcript.McpErrors.Should().Equal("broken");
			var args = File.ReadAllLines(Path.Combine(fake.FullName, "args.txt"));
			args.Should().Contain(["exec", "--json", "--ignore-user-config", "--ephemeral", "--skip-git-repo-check", "--approve-for-me", "say hi"]);
			args.Should().NotContain(a => a.Contains("s3cret", StringComparison.Ordinal));
			args.SkipWhile(a => a != "-C").Skip(1).First().Should().Contain(Path.GetFileName(work.FullName));
			args.Should().NotContain("--max-turns");
			File.ReadAllText(Path.Combine(fake.FullName, "cwd.txt")).Trim().Should().EndWith(Path.GetFileName(work.FullName));
			var env = File.ReadAllLines(Path.Combine(fake.FullName, "env.txt"));
			env.Should().Contain("SILK_MCP_BROKEN_AUTHORIZATION=Bearer s3cret").And.Contain("RUST_LOG=codex_mcp=warn");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task The_runner_prices_the_run_for_the_model_it_asked_for_and_measures_the_duration_codex_does_not_report()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-codex-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = Path.Combine(fake.FullName, "codex");
			File.WriteAllText(script, FakeCodex);
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture("codex/priced-model.stream.jsonl"));
			File.WriteAllText(Path.Combine(fake.FullName, "stderr.txt"), "");
			var spec = new TrialSpec(
				"p",
				work.FullName,
				[],
				3,
				TimeSpan.FromSeconds(30),
				new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName },
				Model: "gpt-5.6-sol"
			);

			var priced = await new CodexRunner(script).RunAsync(spec, CancellationToken.None);
			File.ReadAllLines(Path.Combine(fake.FullName, "args.txt")).Should().Contain(["--model", "gpt-5.6-sol"]);
			var unnamed = await new CodexRunner(script).RunAsync(spec with { Model = null }, CancellationToken.None);

			priced.Usage!.CostUsd.Should().BeApproximately(0.073731, 1e-9);
			priced.Usage.CostEstimated.Should().BeTrue();
			priced.Usage.Duration.Should().BeGreaterThan(TimeSpan.Zero).And.BeLessThan(TimeSpan.FromSeconds(30));
			unnamed.Usage!.CostUsd.Should().BeNull();
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task A_missing_codex_binary_and_an_unusable_server_are_failed_transcripts_not_exceptions()
	{
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var spec = new TrialSpec("p", work.FullName, [], 3, TimeSpan.FromSeconds(5), new Dictionary<string, string>());
			var missing = await new CodexRunner("silk-no-such-codex").RunAsync(spec, CancellationToken.None);
			var sse = new ResolvedMcpServer("s", "sse", "https://x", null, [], new Dictionary<string, string>(), new Dictionary<string, string>());
			var bad = await new CodexRunner("silk-no-such-codex").RunAsync(spec with { McpServers = [sse] }, CancellationToken.None);

			missing.RunFailed.Should().BeTrue();
			missing.FailureReason.Should().Contain("silk-no-such-codex");
			bad.FailureReason.Should().Contain("sse");
		}
		finally
		{
			work.Delete(true);
		}
	}

	[Test]
	public async Task A_run_that_exceeds_the_timeout_is_a_failed_transcript()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-codex-");
		try
		{
			var script = Path.Combine(fake.FullName, "codex");
			File.WriteAllText(script, "#!/bin/sh\nsleep 30\n");
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			var spec = new TrialSpec("p", fake.FullName, [], 3, TimeSpan.FromSeconds(1), new Dictionary<string, string>());

			var transcript = await new CodexRunner(script).RunAsync(spec, CancellationToken.None);

			transcript.RunFailed.Should().BeTrue();
			transcript.FailureReason.Should().Contain("timed out");
		}
		finally
		{
			fake.Delete(true);
		}
	}
}
