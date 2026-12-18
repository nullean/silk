using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class CursorStreamParserTests
{
	private static Transcript Parse(string fixture, IReadOnlyCollection<string>? servers = null) =>
		CursorStreamParser.Parse(Samples.Fixture("cursor/" + fixture), 0, "", servers);

	[Test]
	public void An_mcp_call_has_its_server_tool_input_and_the_text_of_its_result_and_discovery_is_not_a_call_of_the_tool()
	{
		var t = Parse("shout.stream.jsonl");

		t.RunFailed.Should().BeFalse(t.FailureReason);
		t.ToolCalls.Select(c => c.Qualified).Should().Equal("getMcpTools", "echo/shout");
		var shout = t.ToolCalls[1];
		shout.Server.Should().Be("echo");
		shout.Name.Should().Be("shout");
		shout.Input!["text"]!.GetValue<string>().Should().Be("silk");
		shout.Result.Should().Be("SILK");
		shout.IsError.Should().BeFalse();
		t.Called("echo/shout").Should().BeTrue();
		t.ToolCalls[0].Server.Should().BeNull();
		t.ToolCalls[0].Input!.AsObject().ContainsKey("toolCallId").Should().BeFalse();
	}

	[Test]
	public void The_final_answer_is_the_last_assistant_message_not_the_joined_text_of_the_whole_run()
	{
		var t = Parse("shout.stream.jsonl");

		t.FinalAnswer.Should().Be("It returned: `SILK`");
	}

	[Test]
	public void Usage_has_tokens_duration_and_turns_and_invents_no_cost_for_auto()
	{
		var usage = Parse("shout.stream.jsonl").Usage;

		usage.Should().NotBeNull();
		usage.InputTokens.Should().Be(10226);
		usage.OutputTokens.Should().Be(167);
		usage.CachedTokens.Should().Be(32256);
		usage.Duration.Should().Be(TimeSpan.FromMilliseconds(6639));
		usage.Turns.Should().Be(2, "two model calls were tagged");
		usage.CostUsd.Should().BeNull("the model is Auto, which has no price");
	}

	[Test]
	public void A_failed_shell_command_is_an_error_with_its_output_as_the_result()
	{
		var call = Parse("shell-failed.stream.jsonl").ToolCalls.Single();

		call.Name.Should().Be("shell");
		call.Server.Should().BeNull();
		call.IsError.Should().BeTrue();
		call.Result.Should().Contain("No such file or directory");
		call.Input!["command"]!.GetValue<string>().Should().Be("ls /silk-does-not-exist");
	}

	[Test]
	public void A_server_cursor_could_not_find_is_reported_from_both_the_lookup_and_the_call_and_the_call_is_an_error()
	{
		var t = Parse("mcp-broken.stream.jsonl", ["broken"]);

		t.McpErrors.Should().Equal("broken");
		var call = t.ToolCalls.Single(c => c.Server == "broken");
		call.Name.Should().Be("ping");
		call.IsError.Should().BeTrue();
		call.Result.Should().Contain("MCP server does not exist");
		t.RunFailed.Should().BeFalse("Cursor itself reports success");
	}

	[Test]
	public void Each_of_the_two_not_found_signals_is_enough_on_its_own()
	{
		var lines = Samples.Fixture("cursor/mcp-broken.stream.jsonl").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		var lookupOnly = string.Join('\n', lines.Where(l => !l.Contains("\"mcpToolCall\"", StringComparison.Ordinal)));
		var callOnly = string.Join('\n', lines.Where(l => !l.Contains("\"getMcpToolsToolCall\"", StringComparison.Ordinal)));

		string[] ToolCallLines(string text) => [.. text.Split('\n').Where(l => l.Contains("\"type\":\"tool_call\"", StringComparison.Ordinal))];

		ToolCallLines(lookupOnly)
			.Should()
			.Contain(l => l.Contains("namespace", StringComparison.Ordinal))
			.And
			.NotContain(l => l.Contains("does not exist", StringComparison.Ordinal));
		ToolCallLines(callOnly)
			.Should()
			.Contain(l => l.Contains("does not exist", StringComparison.Ordinal))
			.And
			.NotContain(l => l.Contains("namespace", StringComparison.Ordinal));
		CursorStreamParser.Parse(lookupOnly, 0, "", ["broken"]).McpErrors.Should().Equal("broken");
		CursorStreamParser.Parse(callOnly, 0, "", ["broken"]).McpErrors.Should().Equal("broken");
	}

	[Test]
	public void A_result_flagged_as_an_error_fails_the_run_even_when_the_subtype_says_success()
	{
		var flagged = Samples.Fixture("cursor/shout.stream.jsonl").Replace("\"is_error\":false", "\"is_error\":true", StringComparison.Ordinal);

		flagged.Should().Contain("\"is_error\":true");
		CursorStreamParser.Parse(flagged, 0, "").RunFailed.Should().BeTrue();
		Parse("shout.stream.jsonl").RunFailed.Should().BeFalse();
	}

	[Test]
	public void A_server_the_suite_never_configured_is_not_an_infrastructure_error()
	{
		Parse("mcp-broken.stream.jsonl", ["something-else"]).McpErrors.Should().BeEmpty();
		Parse("mcp-broken.stream.jsonl").McpErrors.Should().Equal("broken");
	}

	[Test]
	public void An_error_result_or_no_result_at_all_is_a_failed_run_never_a_silent_pass()
	{
		var errored = CursorStreamParser.Parse("""{"type":"result","subtype":"error","is_error":true,"result":"model overloaded"}""", 1, "");
		var none = CursorStreamParser.Parse("not json\n{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"hi\"}]}}", 0, "boom");

		errored.RunFailed.Should().BeTrue();
		errored.FailureReason.Should().Be("model overloaded");
		none.RunFailed.Should().BeTrue();
		none.FailureReason.Should().Contain("no result event").And.Contain("boom");
	}
}

public class CursorConfigTests
{
	[Test]
	public void Stdio_and_http_servers_become_a_cursor_mcp_json()
	{
		var stdio = new ResolvedMcpServer(
			"echo",
			"stdio",
			null,
			"/bin/x",
			["a"],
			new Dictionary<string, string>(),
			new Dictionary<string, string> { ["K"] = "v" }
		);
		var http = new ResolvedMcpServer(
			"es",
			"http",
			"https://x/mcp",
			null,
			[],
			new Dictionary<string, string> { ["Authorization"] = "Bearer s3cret" },
			new Dictionary<string, string>()
		);

		var servers = CursorConfig.Build([stdio, http])["mcpServers"]!;

		servers["echo"]!["command"]!.GetValue<string>().Should().Be("/bin/x");
		servers["echo"]!["args"]![0]!.GetValue<string>().Should().Be("a");
		servers["echo"]!["env"]!["K"]!.GetValue<string>().Should().Be("v");
		servers["es"]!["url"]!.GetValue<string>().Should().Be("https://x/mcp");
		servers["es"]!["headers"]!["Authorization"]!.GetValue<string>().Should().Be("Bearer s3cret");
	}

	[Test]
	public void An_unknown_server_type_is_refused()
	{
		var bad =
			() => CursorConfig.Build([
				new ResolvedMcpServer("x", "carrier-pigeon", null, null, [], new Dictionary<string, string>(), new Dictionary<string, string>())
			]);

		bad.Should().Throw<InvalidOperationException>().WithMessage("*carrier-pigeon*");
	}

	[Test]
	public void The_registry_knows_cursor()
	{
		AgentRegistry.Names.Should().Contain("cursor");
		AgentRegistry.Create("cursor")!.Name.Should().Be("cursor");
	}
}

/// <summary>Runs <see cref="CursorRunner"/> against a fake cursor-agent script that records how it was called and prints a real captured stream.</summary>
public class CursorRunnerTests
{
	private const string Fake =
		"""
		#!/bin/sh
		printf '%s\n' "$@" > "$SILK_FAKE_DIR/args.txt"
		pwd > "$SILK_FAKE_DIR/cwd.txt"
		cp .cursor/mcp.json "$SILK_FAKE_DIR/mcp-seen.json" 2>/dev/null
		ls -l .cursor/mcp.json > "$SILK_FAKE_DIR/mode.txt" 2>/dev/null
		cat "$SILK_FAKE_DIR/stream.jsonl"
		""";

	private static string MakeFake(DirectoryInfo dir, string script = Fake)
	{
		var path = Path.Combine(dir.FullName, "cursor-agent");
		File.WriteAllText(path, script);
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return path;
	}

	[Test]
	public async Task It_writes_the_servers_into_the_workspace_with_the_documented_flags_then_removes_the_file_and_warns_it_is_not_isolated()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-cursor-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = MakeFake(fake);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture("cursor/mcp-broken.stream.jsonl"));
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

			var transcript = await new CursorRunner(script).RunAsync(spec, CancellationToken.None);

			transcript.RunFailed.Should().BeFalse(transcript.FailureReason);
			transcript.McpErrors.Should().Equal("broken");
			transcript.Warnings.Should().ContainSingle().Which.Should().Contain("not isolated");
			var args = File.ReadAllLines(Path.Combine(fake.FullName, "args.txt"));
			args.Should().Contain(["-p", "--output-format", "stream-json", "--force", "--approve-mcps", "--trust", "say hi"]);
			args.Should().NotContain(a => a.Contains("s3cret", StringComparison.Ordinal));
			args.SkipWhile(a => a != "--workspace").Skip(1).First().Should().Be(work.FullName);
			args.Should().NotContain("--max-turns");
			File.ReadAllText(Path.Combine(fake.FullName, "cwd.txt")).Trim().Should().EndWith(Path.GetFileName(work.FullName));
			JsonNode.Parse(File.ReadAllText(Path.Combine(fake.FullName, "mcp-seen.json")))!["mcpServers"]!["broken"]!["headers"]!["Authorization"]!
				.GetValue<string>()
				.Should()
				.Be("Bearer s3cret");
			File.ReadAllText(Path.Combine(fake.FullName, "mode.txt")).Should().StartWith("-rw-------");
			File.Exists(Path.Combine(work.FullName, ".cursor", "mcp.json")).Should().BeFalse("the file holds credentials and must not outlive the run");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task A_suite_with_no_servers_writes_no_config()
	{
		if (OperatingSystem.IsWindows())
			return;

		var fake = Directory.CreateTempSubdirectory("silk-fake-cursor-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = MakeFake(fake);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture("cursor/shout.stream.jsonl"));
			var spec = new TrialSpec("p", work.FullName, [], 3, TimeSpan.FromSeconds(30), new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName });

			await new CursorRunner(script).RunAsync(spec, CancellationToken.None);

			File.Exists(Path.Combine(fake.FullName, "mcp-seen.json")).Should().BeFalse();
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task The_runner_prices_the_run_for_the_model_it_asked_for()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-cursor-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = MakeFake(fake);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture("cursor/priced-model.stream.jsonl"));
			var spec = new TrialSpec(
				"p",
				work.FullName,
				[],
				3,
				TimeSpan.FromSeconds(30),
				new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName },
				Model: "gpt-5.6-sol"
			);

			var priced = await new CursorRunner(script).RunAsync(spec, CancellationToken.None);
			var unnamed = await new CursorRunner(script).RunAsync(spec with { Model = null }, CancellationToken.None);

			priced.Usage!.CostUsd.Should().BeApproximately(0.1133575, 1e-9);
			priced.Usage.CostEstimated.Should().BeTrue();
			unnamed.Usage!.CostUsd.Should().BeNull();
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task A_missing_binary_a_timeout_and_an_unusable_server_are_failed_transcripts_not_exceptions()
	{
		if (OperatingSystem.IsWindows())
			return;

		var fake = Directory.CreateTempSubdirectory("silk-fake-cursor-");
		try
		{
			var spec = new TrialSpec("p", fake.FullName, [], 3, TimeSpan.FromSeconds(1), new Dictionary<string, string>());
			var missing = await new CursorRunner("silk-no-such-cursor").RunAsync(spec, CancellationToken.None);
			var slow = await new CursorRunner(MakeFake(fake, "#!/bin/sh\nsleep 30\n")).RunAsync(spec, CancellationToken.None);
			var odd = new ResolvedMcpServer("s", "pigeon", null, null, [], new Dictionary<string, string>(), new Dictionary<string, string>());
			var bad = await new CursorRunner("silk-no-such-cursor").RunAsync(spec with { McpServers = [odd] }, CancellationToken.None);

			missing.RunFailed.Should().BeTrue();
			missing.FailureReason.Should().Contain("silk-no-such-cursor");
			slow.RunFailed.Should().BeTrue();
			slow.FailureReason.Should().Contain("timed out");
			bad.FailureReason.Should().Contain("pigeon");
		}
		finally
		{
			fake.Delete(true);
		}
	}
}
