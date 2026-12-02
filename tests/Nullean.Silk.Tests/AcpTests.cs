using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using AwesomeAssertions;
using Nullean.Silk.Agents;
using Nullean.Silk.Agents.Acp;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Tests;

public class AcpTranscriptTests
{
	private static Transcript Build(string fixture, string? failure = null, params string[] servers) =>
		AcpTranscript.Build(AcpTranscript.FromRawOutput(Samples.Fixture("acp/" + fixture)), failure, "", servers);

	[Test]
	public void An_mcp_call_has_its_server_tool_input_and_result_and_the_permission_request_is_not_a_tool_call()
	{
		var t = Build("copilot-shout.jsonl", servers: "echo");

		t.RunFailed.Should().BeFalse(t.FailureReason);
		t.ToolCalls.Should().ContainSingle();
		var call = t.ToolCalls[0];
		call.Qualified.Should().Be("echo/shout");
		call.Input!["text"]!.GetValue<string>().Should().Be("silk");
		call.Result.Should().Be("SILK");
		call.IsError.Should().BeFalse();
		t.Called("echo/shout").Should().BeTrue();
	}

	[Test]
	public void The_final_answer_is_the_message_text_after_the_last_tool_call_joined_from_its_chunks()
	{
		var t = Build("copilot-shout.jsonl", servers: "echo");

		t.FinalAnswer.Should().NotBeNullOrWhiteSpace().And.Contain("SILK");
		t.FinalAnswer.Should().NotContain("shout the word", "narration before the call is not the answer");
	}

	[Test]
	public void Without_the_configured_server_names_the_call_is_a_built_in_tool_named_by_its_title()
	{
		Build("copilot-shout.jsonl").ToolCalls.Single().Qualified.Should().Be("echo-shout");
	}

	[Test]
	public void Usage_takes_the_cache_reads_and_writes_out_of_the_input_count_and_invents_no_cost_or_turns()
	{
		var usage = Build("copilot-shout.jsonl", servers: "echo").Usage;

		usage.Should().NotBeNull();
		usage.OutputTokens.Should().Be(73);
		usage.CachedTokens.Should().BeGreaterThan(0);
		usage.InputTokens.Should().BeLessThan(1000, "36757 input tokens of which 36561 were cache reads and writes");
		usage.Turns.Should().BeNull();
		usage.CostUsd.Should().BeNull();
	}

	[Test]
	public void A_prompt_that_arrived_before_the_mcp_servers_were_ready_looks_like_an_agent_with_no_tool_calls_which_is_why_there_is_a_settle_delay()
	{
		var t = Build("copilot-too-early.jsonl", servers: "echo");

		t.ToolCalls.Should().BeEmpty();
		t.RunFailed.Should().BeFalse();
		t.FinalAnswer.Should().Contain("don't have");
	}

	[Test]
	[Arguments("opencode-auth.jsonl", "authentication")]
	[Arguments("gemini-auth.jsonl", "no longer supported")]
	public void An_error_the_agent_answers_with_fails_the_run_with_its_message_so_an_agent_that_is_not_logged_in_is_not_a_failed_scenario(
		string fixture,
		string expected
	)
	{
		var t = Build(fixture, servers: "echo");

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain(expected).And.Contain("needs authentication");
		t.FinalAnswer.Should().BeNull();
	}

	[Test]
	public void A_failure_the_runner_found_wins_over_the_log()
	{
		Build("copilot-shout.jsonl", "timed out after 00:00:01", "echo").FailureReason.Should().Be("timed out after 00:00:01");
	}

	[Test]
	public void A_conversation_that_never_got_a_stop_reason_is_a_failed_run()
	{
		var log = AcpTranscript.FromRawOutput(Samples.Fixture("acp/copilot-shout.jsonl")).Where(m => m.Message["result"]?["stopReason"] is null).ToList();

		var t = AcpTranscript.Build(log, null, "boom", ["echo"]);

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("never finished").And.Contain("boom");
	}

	[Test]
	public void A_failed_tool_call_update_is_an_error_and_a_later_update_keeps_the_earlier_input()
	{
		var log = AcpTranscript.FromRawOutput(
			string.Join(
				'\n',
				"""{"from":"agent","message":{"method":"session/update","params":{"update":{"sessionUpdate":"tool_call","toolCallId":"1","title":"echo-shout","rawInput":{"text":"a"},"status":"pending"}}}}""",
				"""{"from":"agent","message":{"method":"session/update","params":{"update":{"sessionUpdate":"tool_call_update","toolCallId":"1","status":"failed","rawOutput":"boom"}}}}""",
				"""{"from":"agent","message":{"id":3,"result":{"stopReason":"end_turn"}}}"""
			)
		);

		var call = AcpTranscript.Build(log, null, "", ["echo"]).ToolCalls.Single();

		call.IsError.Should().BeTrue();
		call.Result.Should().Be("boom");
		call.Input!["text"]!.GetValue<string>().Should().Be("a");
		call.Qualified.Should().Be("echo/shout");
	}

	private static Transcript FromLines(params string[] lines) =>
		AcpTranscript.Build(AcpTranscript.FromRawOutput(string.Join('\n', lines)), null, "", ["echo"]);

	private static string Update(string update) => """{"from":"agent","message":{"method":"session/update","params":{"update":""" + update + "}}}";

	private const string Done = """{"from":"agent","message":{"id":3,"result":{"stopReason":"end_turn"}}}""";

	[Test]
	public void Text_the_agent_said_before_a_tool_call_is_narration_and_only_the_text_after_the_last_call_is_the_answer()
	{
		var t = FromLines(
			Update("""{"sessionUpdate":"agent_message_chunk","content":{"text":"Let me look. "}}"""),
			Update("""{"sessionUpdate":"tool_call","toolCallId":"1","title":"echo-shout"}"""),
			Update("""{"sessionUpdate":"agent_message_chunk","content":{"text":"It "}}"""),
			Update("""{"sessionUpdate":"agent_message_chunk","content":{"text":"returned SILK."}}"""),
			Done
		);

		t.FinalAnswer.Should().Be("It returned SILK.");
	}

	[Test]
	public void An_update_without_content_keeps_the_result_an_earlier_one_gave()
	{
		var t = FromLines(
			Update(
				"""{"sessionUpdate":"tool_call_update","toolCallId":"1","title":"echo-shout","status":"in_progress","content":[{"content":{"text":"partial"}}]}"""
			),
			Update("""{"sessionUpdate":"tool_call_update","toolCallId":"1","status":"completed"}"""),
			Done
		);

		t.ToolCalls.Single().Result.Should().Be("partial");
		t.ToolCalls.Single().IsError.Should().BeFalse();
	}

	[Test]
	public void A_log_without_a_stop_reason_and_no_error_still_fails_and_an_error_in_the_log_names_the_failure_when_the_runner_found_none()
	{
		var errorLog = AcpTranscript.FromRawOutput(Samples.Fixture("acp/gemini-auth.jsonl"));

		AcpTranscript.Build(errorLog, "the runner timed out", "", ["echo"]).FailureReason.Should().Be("the runner timed out");
		AcpTranscript.Build(errorLog, null, "", ["echo"]).FailureReason.Should().Contain("no longer supported");
		FromLines(Update("""{"sessionUpdate":"agent_message_chunk","content":{"text":"hi"}}""")).FailureReason.Should().Contain("never finished");
	}

	[Test]
	[Arguments("echo-shout", "echo", "shout")]
	[Arguments("mcp__echo__shout", "echo", "shout")]
	[Arguments("echo_shout", "echo", "shout")]
	[Arguments("echo/shout", "echo", "shout")]
	[Arguments("echo.shout", "echo", "shout")]
	public void Tool_titles_in_the_usual_conventions_are_split_by_the_configured_server_name(string title, string server, string tool)
	{
		AcpTranscript.Identify(title, ["echo"]).Should().Be((server, tool));
	}

	[Test]
	public void The_longest_matching_server_name_wins_and_a_title_naming_no_server_is_a_built_in()
	{
		AcpTranscript.Identify("a-b-tool", ["a", "a-b"]).Should().Be(("a-b", "tool"));
		AcpTranscript.Identify("Read file", ["echo"]).Should().Be((null, "Read file"));
		AcpTranscript.Identify("echo-", ["echo"]).Should().Be((null, "echo-"));
	}

	[Test]
	public void The_raw_output_round_trips_the_conversation_with_who_said_what()
	{
		var log = AcpTranscript.FromRawOutput(Samples.Fixture("acp/copilot-shout.jsonl"));

		log.First().FromAgent.Should().BeFalse();
		log.Should().Contain(m => m.FromAgent);
		AcpTranscript
			.FromRawOutput(AcpTranscript.ToRawOutput(log))
			.Select(m => (m.FromAgent, m.Message.ToJsonString()))
			.Should()
			.Equal(log.Select(m => (m.FromAgent, m.Message.ToJsonString())));
	}
}

internal sealed class ChannelTextReader(ChannelReader<string?> lines) : TextReader
{
	public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
	{
		try
		{
			return await lines.ReadAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (ChannelClosedException)
		{
			return null;
		}
	}

	public override Task<string?> ReadLineAsync() => ReadLineAsync(CancellationToken.None).AsTask();
}

internal sealed class ChannelTextWriter(ChannelWriter<string> lines) : TextWriter
{
	public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

	public override Task WriteLineAsync(string? value)
	{
		lines.TryWrite(value ?? "");
		return Task.CompletedTask;
	}
}

public class AcpConnectionTests
{
	/// <summary>A connection wired to in-memory channels; the test plays the agent.</summary>
	private sealed class Rig : IDisposable
	{
		private readonly Channel<string?> _toClient = Channel.CreateUnbounded<string?>();
		private readonly Channel<string> _fromClient = Channel.CreateUnbounded<string>();

		public Rig() => Connection = new AcpConnection(new ChannelTextReader(_toClient.Reader), new ChannelTextWriter(_fromClient.Writer));

		public AcpConnection Connection { get; }

		public async Task<JsonObject> ReadClientAsync() =>
			(JsonObject)JsonNode.Parse(await _fromClient.Reader.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token))!;

		public void AgentSays(string line) => _toClient.Writer.TryWrite(line);

		public void AgentEnds() => _toClient.Writer.TryComplete();

		public void Dispose()
		{
			_toClient.Writer.TryComplete();
			Connection.Dispose();
		}
	}

	private static string Reply(JsonObject request, string result) =>
		"{\"jsonrpc\":\"2.0\",\"id\":" + request["id"]!.ToJsonString() + ",\"result\":" + result + "}";

	private static string ReplyError(JsonObject request, string error) =>
		"{\"jsonrpc\":\"2.0\",\"id\":" + request["id"]!.ToJsonString() + ",\"error\":" + error + "}";

	[Test]
	public async Task A_response_completes_the_request_with_the_matching_id_even_when_they_arrive_out_of_order()
	{
		using var rig = new Rig();
		var first = rig.Connection.RequestAsync("a", null, CancellationToken.None);
		var second = rig.Connection.RequestAsync("b", null, CancellationToken.None);
		var one = await rig.ReadClientAsync();
		var two = await rig.ReadClientAsync();

		rig.AgentSays(Reply(two, """{"which":"b"}"""));
		rig.AgentSays(Reply(one, """{"which":"a"}"""));

		(await second)!["which"]!.GetValue<string>().Should().Be("b");
		(await first)!["which"]!.GetValue<string>().Should().Be("a");
		one["method"]!.GetValue<string>().Should().Be("a");
		one["jsonrpc"]!.GetValue<string>().Should().Be("2.0");
	}

	[Test]
	public async Task An_error_response_is_an_exception_carrying_the_code_and_message()
	{
		using var rig = new Rig();
		var request = rig.Connection.RequestAsync("x", null, CancellationToken.None);
		var sent = await rig.ReadClientAsync();

		rig.AgentSays(ReplyError(sent, """{"code":-32000,"message":"log in first"}"""));

		var e = (await request.Invoking(r => r).Should().ThrowAsync<AcpException>()).Which;
		e.Code.Should().Be(-32000);
		e.Message.Should().Be("log in first");
	}

	[Test]
	public async Task When_the_agents_output_ends_a_pending_request_fails_instead_of_hanging()
	{
		using var rig = new Rig();
		var request = rig.Connection.RequestAsync("x", null, CancellationToken.None);
		await rig.ReadClientAsync();

		rig.AgentEnds();

		await request.Invoking(r => r).Should().ThrowAsync<InvalidOperationException>().WithMessage("*ended*");
	}

	[Test]
	public async Task A_permission_request_is_answered_with_allow_once_and_the_answer_names_the_request_id()
	{
		using var rig = new Rig();

		rig.AgentSays(
			"""{"jsonrpc":"2.0","id":"p-7","method":"session/request_permission","params":{"options":[{"optionId":"no","kind":"reject_once"},{"optionId":"always","kind":"allow_always"},{"optionId":"once","kind":"allow_once"}]}}"""
		);

		var answer = await rig.ReadClientAsync();
		answer["id"]!.GetValue<string>().Should().Be("p-7");
		answer["result"]!["outcome"]!["outcome"]!.GetValue<string>().Should().Be("selected");
		answer["result"]!["outcome"]!["optionId"]!.GetValue<string>().Should().Be("once");
	}

	[Test]
	public async Task A_permission_request_with_nothing_to_allow_is_cancelled()
	{
		using var rig = new Rig();

		rig.AgentSays("""{"jsonrpc":"2.0","id":4,"method":"session/request_permission","params":{"options":[{"optionId":"no","kind":"reject_once"}]}}""");

		var answer = await rig.ReadClientAsync();
		answer["result"]!["outcome"]!["outcome"]!.GetValue<string>().Should().Be("cancelled");
		answer["result"]!["outcome"]!["optionId"].Should().BeNull();
	}

	[Test]
	public void The_permission_choice_falls_back_to_any_allow_and_cancels_when_nothing_allows()
	{
		AcpConnection
			.ChooseOption(JsonNode.Parse("""[{"optionId":"a","kind":"allow_always"},{"optionId":"r","kind":"reject_once"}]""")!.AsArray())
			.Should()
			.Be("a");
		AcpConnection.ChooseOption(JsonNode.Parse("""[{"optionId":"r","kind":"reject_once"}]""")!.AsArray()).Should().BeNull();
		AcpConnection.ChooseOption(null).Should().BeNull();
	}

	[Test]
	public async Task An_agent_request_silk_does_not_support_is_refused_not_ignored()
	{
		using var rig = new Rig();

		rig.AgentSays("""{"jsonrpc":"2.0","id":9,"method":"fs/read_text_file","params":{"path":"/x"}}""");

		var answer = await rig.ReadClientAsync();
		answer["id"]!.GetValue<int>().Should().Be(9);
		answer["error"]!["code"]!.GetValue<int>().Should().Be(-32601);
		answer["error"]!["message"]!.GetValue<string>().Should().Contain("fs/read_text_file");
	}

	[Test]
	public async Task Notifications_are_logged_in_order_with_the_requests_and_noise_lines_are_kept_apart()
	{
		using var rig = new Rig();
		var request = rig.Connection.RequestAsync("go", null, CancellationToken.None);
		var sent = await rig.ReadClientAsync();

		rig.AgentSays("starting up...");
		rig.AgentSays("""{"jsonrpc":"2.0","method":"session/update","params":{"update":{"sessionUpdate":"plan"}}}""");
		rig.AgentSays(Reply(sent, """{}"""));
		await request;

		rig.Connection.Noise.Should().Equal("starting up...");
		rig
			.Connection
			.Log
			.Select(m => (m.FromAgent, m.Message["method"]?.GetValue<string>()))
			.Should()
			.Equal((false, "go"), (true, "session/update"), (true, null));
	}
}

public class AcpDescribeTests
{
	private static ResolvedMcpServer Server(string type, string name = "s") =>
		new(
			name,
			type,
			"https://x/mcp",
			"/bin/x",
			["a"],
			new Dictionary<string, string> { ["Authorization"] = "Bearer t" },
			new Dictionary<string, string> { ["K"] = "v" }
		);

	[Test]
	public void A_stdio_server_takes_its_env_as_a_list_of_name_value_pairs()
	{
		var d = AcpRunner.Describe(Server("stdio"), null);

		d["command"]!.GetValue<string>().Should().Be("/bin/x");
		d["args"]![0]!.GetValue<string>().Should().Be("a");
		d["env"]![0]!["name"]!.GetValue<string>().Should().Be("K");
		d["env"]![0]!["value"]!.GetValue<string>().Should().Be("v");
		d["type"].Should().BeNull();
	}

	[Test]
	public void An_http_server_is_refused_unless_the_agent_said_it_supports_http_and_then_carries_headers_as_pairs()
	{
		var refuse = () => AcpRunner.Describe(Server("http"), JsonNode.Parse("""{"http":false,"sse":true}"""));
		var none = () => AcpRunner.Describe(Server("http"), null);
		var d = AcpRunner.Describe(Server("http"), JsonNode.Parse("""{"http":true}"""));

		refuse.Should().Throw<InvalidOperationException>().WithMessage("*does not support http*");
		none.Should().Throw<InvalidOperationException>();
		d["type"]!.GetValue<string>().Should().Be("http");
		d["url"]!.GetValue<string>().Should().Be("https://x/mcp");
		d["headers"]![0]!["name"]!.GetValue<string>().Should().Be("Authorization");
		d["headers"]![0]!["value"]!.GetValue<string>().Should().Be("Bearer t");
	}

	[Test]
	public void Sse_needs_the_sse_capability_and_an_unknown_type_is_refused()
	{
		AcpRunner.Describe(Server("sse"), JsonNode.Parse("""{"sse":true}""").AsObject())["type"]!.GetValue<string>().Should().Be("sse");
		var noSse = () => AcpRunner.Describe(Server("sse"), JsonNode.Parse("""{"http":true}"""));
		var odd = () => AcpRunner.Describe(Server("pigeon"), null);

		noSse.Should().Throw<InvalidOperationException>();
		odd.Should().Throw<InvalidOperationException>().WithMessage("*pigeon*");
	}

	[Test]
	public void The_registry_knows_the_acp_agents()
	{
		AgentRegistry.Names.Should().Contain(["gemini", "copilot", "opencode"]);
		AgentRegistry.Create("copilot")!.Name.Should().Be("copilot");
		AgentRegistry.Create("opencode")!.Name.Should().Be("opencode");
		AgentRegistry.Create("gemini")!.Name.Should().Be("gemini");
	}
}

/// <summary>Runs <see cref="AcpRunner"/> against a fake agent script that replays a captured conversation: one block of agent lines for each line the client sends.</summary>
public class AcpRunnerTests
{
	private const string Replay =
		"""
		#!/bin/sh
		n=0
		while IFS= read -r line; do
		  n=$((n+1))
		  printf '%s\n' "$line" >> "$SILK_FAKE_DIR/client.txt"
		  if [ -f "$SILK_FAKE_DIR/block$n.txt" ]; then cat "$SILK_FAKE_DIR/block$n.txt"; fi
		done
		""";

	private static string MakeReplay(DirectoryInfo dir, string fixture)
	{
		var script = Path.Combine(dir.FullName, "agent.sh");
		File.WriteAllText(script, Replay);
		File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		var n = 0;
		List<string> block = [];

		void Flush()
		{
			if (n > 0)
				File.WriteAllText(Path.Combine(dir.FullName, $"block{n}.txt"), string.Join('\n', block) + (block.Count > 0 ? "\n" : ""));
			block = [];
		}

		foreach (var m in AcpTranscript.FromRawOutput(Samples.Fixture("acp/" + fixture)))
		{
			if (m.FromAgent)
			{
				block.Add(m.Message.ToJsonString());
			}
			else
			{
				Flush();
				n++;
			}
		}

		Flush();
		return script;
	}

	private static TrialSpec Spec(string work, string fake, params ResolvedMcpServer[] servers) =>
		new("say hi", work, servers, 7, TimeSpan.FromSeconds(30), new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake, ["SILK_ACP_SETTLE_MS"] = "0" });

	private static ResolvedMcpServer Echo() =>
		new("echo", "stdio", null, "/bin/echo-server", ["--x"], new Dictionary<string, string>(), new Dictionary<string, string>());

	[Test]
	public async Task It_walks_initialize_session_new_and_prompt_allows_the_permission_and_builds_the_transcript()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-acp-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = MakeReplay(fake, "copilot-shout.jsonl");

			var t = await new AcpRunner("fake", script, ["--acp"]).RunAsync(Spec(work.FullName, fake.FullName, Echo()), CancellationToken.None);

			t.RunFailed.Should().BeFalse(t.FailureReason);
			t.ToolCalls.Single().Qualified.Should().Be("echo/shout");
			t.FinalAnswer.Should().Contain("SILK");
			var sent = File.ReadAllLines(Path.Combine(fake.FullName, "client.txt")).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();
			sent.Select(m => m["method"]?.GetValue<string>()).Should().Equal("initialize", "session/new", "session/prompt", null);
			sent[0]["params"]!["clientCapabilities"]!["terminal"]!.GetValue<bool>().Should().BeFalse();
			sent[0]["params"]!["clientCapabilities"]!["fs"]!["readTextFile"]!.GetValue<bool>().Should().BeFalse();
			sent[1]["params"]!["cwd"]!.GetValue<string>().Should().Be(work.FullName);
			sent[1]["params"]!["mcpServers"]![0]!["command"]!.GetValue<string>().Should().Be("/bin/echo-server");
			sent[2]["params"]!["prompt"]![0]!["text"]!.GetValue<string>().Should().Be("say hi");
			sent[3]["result"]!["outcome"]!["optionId"]!.GetValue<string>().Should().Be("allow_once");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task An_agent_that_answers_session_new_with_an_authentication_error_is_a_failed_transcript_with_that_message()
	{
		if (OperatingSystem.IsWindows())
			return;

		var fake = Directory.CreateTempSubdirectory("silk-fake-acp-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = MakeReplay(fake, "gemini-auth.jsonl");

			var t = await new AcpRunner("fake", script, ["--acp"]).RunAsync(Spec(work.FullName, fake.FullName, Echo()), CancellationToken.None);

			t.RunFailed.Should().BeTrue();
			t.FailureReason.Should().Contain("needs authentication").And.Contain("no longer supported");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task The_settle_delay_applies_only_when_there_are_servers_and_the_environment_overrides_it()
	{
		if (OperatingSystem.IsWindows())
			return;

		var fake = Directory.CreateTempSubdirectory("silk-fake-acp-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = MakeReplay(fake, "copilot-shout.jsonl");
			var runner = new AcpRunner("fake", script, ["--acp"], TimeSpan.FromMilliseconds(700));
			var noOverride = Spec(work.FullName, fake.FullName, Echo());
			noOverride = noOverride with { Environment = new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName } };

			var watch = Stopwatch.StartNew();
			await runner.RunAsync(noOverride, CancellationToken.None);
			var withServers = watch.Elapsed;
			watch.Restart();
			await runner.RunAsync(noOverride with { McpServers = [] }, CancellationToken.None);
			var withoutServers = watch.Elapsed;
			watch.Restart();
			await runner.RunAsync(Spec(work.FullName, fake.FullName, Echo()), CancellationToken.None);
			var overridden = watch.Elapsed;

			withServers.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(650));
			withoutServers.Should().BeLessThan(TimeSpan.FromMilliseconds(600));
			overridden.Should().BeLessThan(TimeSpan.FromMilliseconds(600));
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task A_missing_binary_a_silent_agent_that_times_out_and_an_unsupported_server_are_failed_transcripts_not_exceptions()
	{
		if (OperatingSystem.IsWindows())
			return;

		var fake = Directory.CreateTempSubdirectory("silk-fake-acp-");
		try
		{
			var silent = Path.Combine(fake.FullName, "silent.sh");
			File.WriteAllText(silent, "#!/bin/sh\nsleep 30\n");
			File.SetUnixFileMode(silent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			var spec = new TrialSpec("p", fake.FullName, [], 3, TimeSpan.FromSeconds(1), new Dictionary<string, string>());
			var sse = new ResolvedMcpServer("s", "pigeon", "https://x", null, [], new Dictionary<string, string>(), new Dictionary<string, string>());

			var missing = await new AcpRunner("x", "silk-no-such-agent", ["--acp"]).RunAsync(spec, CancellationToken.None);
			var slow = await new AcpRunner("x", silent, []).RunAsync(spec, CancellationToken.None);
			var unsupported = await new AcpRunner("x", MakeReplay(fake, "copilot-shout.jsonl"), []).RunAsync(
				spec with
				{
					McpServers = [sse],
					Environment = new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName, ["SILK_ACP_SETTLE_MS"] = "0" }
				},
				CancellationToken.None
			);

			missing.RunFailed.Should().BeTrue();
			missing.FailureReason.Should().Contain("silk-no-such-agent");
			slow.RunFailed.Should().BeTrue();
			slow.FailureReason.Should().Contain("timed out");
			unsupported.RunFailed.Should().BeTrue();
			unsupported.FailureReason.Should().Contain("pigeon");
		}
		finally
		{
			fake.Delete(true);
		}
	}
}
