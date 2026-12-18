using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Checking;
using Nullean.Silk.Judging;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>A claude-like agent: it answers each message with the next canned run and records the session id it was asked to resume.</summary>
internal sealed class ConversationalAgent(params Transcript[] runs) : IAgentRunner
{
	private int _next;

	public List<(string Prompt, string? Resume)> Calls { get; } = [];

	public string Name => "fake-claude";

	public string? SkillsDirectory => null;

	public bool SupportsConversations => true;

	public Task<Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken)
	{
		Calls.Add((spec.Prompt, spec.ResumeSessionId));
		return Task.FromResult(runs[Math.Min(_next++, runs.Length - 1)]);
	}
}

internal sealed class ScriptedUser(params object[] moves) : IUserSimulator
{
	private int _next;

	public List<int> HistorySizes { get; } = [];

	public Task<SimulatedUser> NextAsync(ConversationSpec spec, IReadOnlyList<Turn> history, CancellationToken cancellationToken)
	{
		HistorySizes.Add(history.Count);
		var move = moves[_next++];
		if (move is Exception e)
			throw e;
		return Task.FromResult((SimulatedUser)move);
	}
}

public class ConversationTests
{
	private static SimulatedUser Says(string text) => new(SimulatedKind.Message, text);

	private static readonly SimulatedUser Done = new(SimulatedKind.Done, "");

	private static readonly SimulatedUser Stuck = new(SimulatedKind.Stuck, "");

	private static Transcript Reply(string answer, string? session = "s-1", Usage? usage = null, params ToolCall[] calls) =>
		new("raw-" + answer, calls, answer, false, null, usage, SessionId: session);

	private static ConversationSpec Spec(string[]? script = null, string? opening = null, int maxTurns = 10, long? maxTokens = null, int? maxSeconds = null) =>
		new("a careful user", "set up cases", opening, script ?? [], maxTurns, maxTokens, maxSeconds);

	private static TrialSpec Trial(ISandbox? sandbox = null) =>
		new("unused", Path.GetTempPath(), [], 5, TimeSpan.FromSeconds(30), new Dictionary<string, string>(), Sandbox: sandbox);

	private static Task<Transcript> Run(IAgentRunner agent, IUserSimulator user, ConversationSpec spec, ISandbox? sandbox = null) =>
		ConversationDriver.RunAsync(agent, user, spec, Trial(sandbox), TextWriter.Null, CancellationToken.None);

	[Test]
	public async Task The_script_goes_first_then_the_simulator_and_every_turn_after_the_first_resumes_the_session()
	{
		var agent = new ConversationalAgent(Reply("a1"), Reply("a2"), Reply("a3"));
		var user = new ScriptedUser(Says("third"), Done);

		var t = await Run(agent, user, Spec(["first", "second"]));

		agent.Calls.Should().Equal(("first", null), ("second", "s-1"), ("third", "s-1"));
		t.Turns!.Select(x => x.User).Should().Equal("first", "second", "third");
		t.Turns!.Select(x => x.Assistant).Should().Equal("a1", "a2", "a3");
		t.Termination.Should().Be(Termination.Done);
		t.FinalAnswer.Should().Be("a3");
		t.RunFailed.Should().BeFalse();
		user.HistorySizes.Should().Equal([2, 3], "the simulator sees the turns played so far, and is first asked after the script ran out");
	}

	[Test]
	public async Task An_opening_is_the_first_message_and_the_simulator_continues()
	{
		var agent = new ConversationalAgent(Reply("a1"), Reply("a2"));
		var user = new ScriptedUser(Says("more"), Done);

		var t = await Run(agent, user, Spec(opening: "hello there"));

		agent.Calls.Select(c => c.Prompt).Should().Equal("hello there", "more");
		t.Termination.Should().Be(Termination.Done);
	}

	[Test]
	public async Task Without_a_script_or_opening_the_simulator_writes_the_first_message()
	{
		var agent = new ConversationalAgent(Reply("a1"));
		var user = new ScriptedUser(Says("hi"), Done);

		var t = await Run(agent, user, Spec());

		agent.Calls.Should().Equal(("hi", null));
		user.HistorySizes.Should().Equal([0, 1]);
		t.Turns.Should().ContainSingle();
	}

	[Test]
	public async Task The_turn_limit_ends_the_conversation()
	{
		var agent = new ConversationalAgent(Reply("a"));
		var user = new ScriptedUser(Says("1"), Says("2"), Says("3"));

		var t = await Run(agent, user, Spec(maxTurns: 2));

		t.Turns.Should().HaveCount(2);
		t.Termination.Should().Be(Termination.MaxTurns);
		t.RunFailed.Should().BeFalse("the reason is informational");
	}

	[Test]
	public async Task A_stuck_simulator_ends_the_conversation_without_failing_it()
	{
		var t = await Run(new ConversationalAgent(Reply("a")), new ScriptedUser(Says("x"), Stuck), Spec());

		t.Termination.Should().Be(Termination.Stuck);
		t.RunFailed.Should().BeFalse();
	}

	[Test]
	public async Task The_token_budget_ends_the_conversation_once_exceeded()
	{
		var usage = new Usage(600, 100, null, null, null, null);
		var agent = new ConversationalAgent(Reply("a", usage: usage));

		var t = await Run(agent, new ScriptedUser(Says("1"), Says("2"), Says("3")), Spec(maxTokens: 1000));

		t.Turns.Should().HaveCount(2, "700 tokens after turn 1 is within 1000, 1400 after turn 2 is over");
		t.Termination.Should().Be(Termination.MaxTokens);
		t.Usage!.InputTokens.Should().Be(1200);
		t.Usage.OutputTokens.Should().Be(200);
	}

	[Test]
	public async Task The_time_budget_ends_the_conversation()
	{
		var t = await Run(new ConversationalAgent(Reply("a")), new ScriptedUser(Says("1"), Says("2")), Spec(maxSeconds: -1));

		t.Termination.Should().Be(Termination.MaxDuration);
		t.Turns.Should().ContainSingle();
	}

	[Test]
	public async Task A_failed_turn_fails_the_conversation_and_keeps_what_was_said()
	{
		var failed = Transcript.Failed("claude exited 1") with { SessionId = "s-1" };
		var agent = new ConversationalAgent(Reply("a1"), failed);

		var t = await Run(agent, new ScriptedUser(Says("again")), Spec(["go"]));

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Be("turn 2: claude exited 1");
		t.Termination.Should().Be(Termination.AgentError);
		t.Turns.Should().HaveCount(2);
	}

	[Test]
	public async Task An_agent_that_reports_no_session_id_cannot_continue()
	{
		var t = await Run(new ConversationalAgent(Reply("a", session: null)), new ScriptedUser(Says("x")), Spec(["go"]));

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("session id");
		t.Termination.Should().Be(Termination.AgentError);
	}

	[Test]
	public async Task A_simulator_that_throws_is_a_simulator_error_and_the_turns_so_far_are_kept()
	{
		var user = new ScriptedUser(new JudgeTruncatedException("cut"));

		var t = await Run(new ConversationalAgent(Reply("a")), user, Spec(["go"]));

		t.RunFailed.Should().BeTrue();
		t.Termination.Should().Be(Termination.SimulatorError);
		t.FailureReason.Should().Contain("simulated user failed").And.Contain("simulator.max_tokens");
		t.Turns.Should().ContainSingle();
	}

	[Test]
	public async Task A_simulator_that_ends_before_any_message_is_a_failure()
	{
		var t = await Run(new ConversationalAgent(Reply("a")), new ScriptedUser(Done), Spec());

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("before sending a message");
	}

	[Test]
	public async Task An_agent_that_cannot_continue_a_session_is_refused()
	{
		var t = await Run(new FakeAgent(_ => Reply("a")), new ScriptedUser(), Spec(["go"]));

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("cannot continue a session");
	}

	[Test]
	public async Task The_docker_sandbox_is_refused()
	{
		var t = await Run(new ConversationalAgent(Reply("a")), new ScriptedUser(), Spec(["go"]), new NoSandbox());

		t.RunFailed.Should().BeTrue();
		t.FailureReason.Should().Contain("Docker sandbox");
	}

	[Test]
	public async Task Tool_calls_usage_and_warnings_from_every_turn_are_merged()
	{
		var first = Reply("a1", usage: new Usage(10, 5, 1, 0.01, 2, TimeSpan.FromSeconds(1)), calls: Call("one")) with { Warnings = ["w"] };
		var second = Reply("a2", usage: new Usage(20, 6, 2, 0.02, 3, TimeSpan.FromSeconds(2)), calls: Call("two")) with { Warnings = ["w"] };

		var t = await Run(new ConversationalAgent(first, second), new ScriptedUser(Done), Spec(["x", "y"]));

		t.ToolCalls.Select(c => c.Name).Should().Equal("one", "two");
		t.Turns!.Select(x => x.ToolCalls.Count).Should().Equal(1, 1);
		t.Usage.Should().Be(new Usage(30, 11, 3, 0.03, 5, TimeSpan.FromSeconds(3)));
		t.Warnings.Should().Equal("w");
		t.Called("two").Should().BeTrue();
	}

	[Test]
	public async Task An_estimated_cost_stays_marked_estimated_when_the_turns_are_summed()
	{
		var first = Reply("a1", usage: new Usage(10, 5, 1, 0.01, 2, TimeSpan.FromSeconds(1), "gpt-5.6-sol", true));
		var second = Reply("a2", usage: new Usage(20, 6, 2, 0.02, 3, TimeSpan.FromSeconds(2), "gpt-5.6-sol", true));

		var t = await Run(new ConversationalAgent(first, second), new ScriptedUser(Done), Spec(["x", "y"]));

		t.Usage!.CostEstimated.Should().BeTrue();
		t.Usage.Model.Should().Be("gpt-5.6-sol");
		t.Usage.CostUsd.Should().BeApproximately(0.03, 1e-9);
	}

	private sealed class NoSandbox : ISandbox
	{
		public SandboxedCommand Wrap(
			string fileName,
			IReadOnlyList<string> arguments,
			string workingDirectory,
			IReadOnlyDictionary<string, string?> environment
		) => throw new NotSupportedException();
	}

	[Test]
	public void The_simulator_prompt_has_persona_goal_and_history_and_a_marker_means_the_end()
	{
		var history = new[] { new Turn("hi", "hello", [Call("shout", "echo")]) };

		var prompt = SimulatorFormat.BuildPrompt(Spec(), history);

		prompt.Should().Contain("a careful user").And.Contain("set up cases").And.Contain("[User]: hi").And.Contain("[Assistant used tools: echo/shout]");
		prompt.Should().Contain("[Assistant]: hello").And.Contain("next message");
		SimulatorFormat.BuildPrompt(Spec(), []).Should().Contain("(nothing yet)").And.Contain("first message");
		SimulatorFormat.Parse(" <done/> ").Kind.Should().Be(SimulatedKind.Done);
		SimulatorFormat.Parse("<STUCK/>").Kind.Should().Be(SimulatedKind.Stuck);
		SimulatorFormat.Parse("  what about X? ").Should().Be(Says("what about X?"));
		((Action)(() => SimulatorFormat.Parse("  "))).Should().Throw<FormatException>();
		SimulatorFormat.System.Should().Contain("<done/>").And.Contain("<stuck/>").And.Contain("DATA");
	}

	[Test]
	public async Task A_chat_backed_simulator_sends_the_prompt_and_reads_the_reply()
	{
		var chat = new RecordingChat("<done/>");

		var next = await new ChatUserSimulator(chat).NextAsync(Spec(), [], CancellationToken.None);

		next.Kind.Should().Be(SimulatedKind.Done);
		chat.System.Should().Be(SimulatorFormat.System);
		chat.User.Should().Contain("set up cases");
	}

	private sealed class RecordingChat(string reply) : IChatClient
	{
		public string Model => "fake";

		public string? System { get; private set; }

		public string? User { get; private set; }

		public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
		{
			System = system;
			User = user;
			return Task.FromResult(reply);
		}
	}

	// ---- scoped answer checks

	private static Transcript Talk(params string?[] answers) =>
		new("raw", [], answers[^1], false, null, Turns: [.. answers.Select((a, i) => new Turn("u" + (i + 1), a, []))]);

	private static IReadOnlyList<string> Violations(Check check, Transcript t) => StructuralCheck.Violations(Scenario([check]), t);

	[Test]
	public void A_turn_number_checks_that_turn_and_any_checks_all_of_them()
	{
		var t = Talk("alpha", "beta", "gamma");

		Violations(new AnswerContainsCheck("alpha", Turn: new TurnSelector(1)), t).Should().BeEmpty();
		Violations(new AnswerContainsCheck("alpha", Turn: new TurnSelector(2)), t)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("turn 2 does not contain 'alpha'");
		Violations(new AnswerContainsCheck("alpha"), t).Should().ContainSingle("final is the default").Which.Should().Contain("does not contain");
		Violations(new AnswerContainsCheck("beta", Turn: new TurnSelector(Any: true)), t).Should().BeEmpty();
		Violations(new AnswerContainsCheck("delta", Turn: new TurnSelector(Any: true)), t)
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("no assistant turn contains 'delta'");
		Violations(new AnswerContainsAnyCheck(["x", "gamma"], Turn: new TurnSelector(3)), t).Should().BeEmpty();
		Violations(new AnswerMatchesCheck("^be", Turn: new TurnSelector(2)), t).Should().BeEmpty();
		Violations(new AnswerLengthCheck(null, 3, new TurnSelector(2)), t).Should().ContainSingle();
	}

	[Test]
	public void A_turn_that_did_not_happen_or_gave_no_answer_fails_the_check()
	{
		Violations(new AnswerContainsCheck("a", Turn: new TurnSelector(5)), Talk("a", "b")).Should().ContainSingle().Which.Should().Contain("only 2 turn(s)");
		Violations(new AnswerContainsCheck("a", Turn: new TurnSelector(1)), Talk(null, "a")).Should().ContainSingle();
		Violations(new AnswerContainsCheck("a", Turn: new TurnSelector(Any: true)), Talk((string?)null)).Should().ContainSingle();
	}

	// ---- loader

	private const string Conv =
		"""
		name: s
		simulator:
		  model: m
		  max_tokens: 500
		scenarios:
		  - id: c
		    success_criteria: done
		    conversation:
		      persona: a user
		      goal: a goal
		      opening: hi
		      script: [one, two]
		      max_turns: 4
		      max_tokens: 9000
		      max_duration_seconds: 60
		    checks:
		      - answer_contains: {value: ok, turn: 1}
		      - answer_contains: {value: ok, turn: any}
		      - answer_contains: {value: ok, turn: final}
		""";

	[Test]
	public void A_conversation_loads_with_its_simulator_and_turn_selectors()
	{
		var suite = SuiteLoader.Parse(Conv);

		suite.Simulator.Should().Be(new SimulatorSpec("m", 500));
		var c = suite.Scenarios.Single();
		var conv = c.Conversation!;
		(conv.Persona, conv.Goal, conv.Opening, conv.MaxTurns, conv.MaxTokens, conv.MaxDurationSeconds).Should().Be(("a user", "a goal", "hi", 4, 9000L, 60));
		conv.Script.Should().Equal("one", "two");
		c.Prompt.Should().Be("one", "the script's first line is the first message");
		c.Checks.OfType<AnswerContainsCheck>().Select(x => x.Turn).Should().Equal(new TurnSelector(1), new TurnSelector(Any: true), TurnSelector.Final);
	}

	[Test]
	public void The_first_message_is_the_opening_when_there_is_no_script_and_max_turns_defaults_to_ten()
	{
		var suite = SuiteLoader.Parse(
			"""
			name: s
			scenarios:
			  - id: c
			    success_criteria: x
			    conversation: {persona: p, goal: g, opening: hello}
			"""
		);

		suite.Scenarios[0].Prompt.Should().Be("hello");
		suite.Scenarios[0].Conversation!.MaxTurns.Should().Be(10);
	}

	[Test]
	[Arguments("temperature: 0.2", "temperature")]
	[Arguments("nope: 1", "nope")]
	public void A_simulator_with_a_setting_it_cannot_honour_is_rejected(string line, string message) =>
		((Action)(() => SuiteLoader.Parse($"name: s\nsimulator:\n  {line}\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c\n")))
			.Should()
			.Throw<FormatException>()
			.WithMessage($"*{message}*");

	[Test]
	public void Conversation_mistakes_are_named()
	{
		static string Doc(string scenario) => $"name: s\nscenarios:\n  - id: c\n    success_criteria: x\n{scenario}";

		Action Load(string scenario) => () => SuiteLoader.Parse(Doc(scenario));

		Load("    prompt: p\n    conversation: {persona: p, goal: g, opening: o}\n").Should().Throw<FormatException>().WithMessage("*prompt*conversation*");
		Load("    conversation: {persona: p, goal: g, opening: o, nope: 1}\n").Should().Throw<FormatException>().WithMessage("*nope*");
		Load("    conversation: {persona: p, opening: o}\n").Should().Throw<FormatException>().WithMessage("*goal*");
		Load("    conversation: {persona: p, goal: g, opening: o}\n    checks:\n      - answer_contains: ok\n")
			.Should()
			.Throw<FormatException>()
			.WithMessage("*turn*");
		Load("    prompt: p\n    checks:\n      - answer_contains: {value: ok, turn: 1}\n").Should().Throw<FormatException>().WithMessage("*turn*");
		Load("    conversation: {persona: p, goal: g, opening: o}\n    checks:\n      - answer_length: {max: 5, turn: any}\n")
			.Should()
			.Throw<FormatException>()
			.WithMessage("*any*");
	}

	// ---- storage and what the judge sees

	[Test]
	public void Turns_session_and_termination_survive_the_transcript_json_round_trip()
	{
		var original = new Transcript(
			"raw",
			[Call("shout", "echo")],
			"two",
			false,
			null,
			Turns: [new Turn("u1", "one", [Call("shout", "echo")]), new Turn("u2", "two", [])],
			SessionId: "abc",
			Termination: Termination.Done
		);

		var back = TranscriptJson.FromJson(JsonNode.Parse(TranscriptJson.ToJson(original).ToJsonString()));

		back.SessionId.Should().Be("abc");
		back.Termination.Should().Be("done");
		back.Turns!.Select(t => (t.User, t.Assistant, t.ToolCalls.Count)).Should().Equal(("u1", "one", 1), ("u2", "two", 0));
		back.Turns![0].ToolCalls[0].Qualified.Should().Be("echo/shout");
	}

	[Test]
	public void The_judge_sees_every_turn_with_its_tools_and_how_the_conversation_ended()
	{
		var t = new Transcript(
			"raw",
			[],
			"two",
			false,
			null,
			Turns: [new Turn("u1", "one", [Call("shout", "echo", result: "SILK")]), new Turn("u2", "two", [])],
			Termination: Termination.MaxTurns
		);

		var text = JudgeFormat.TranscriptText(t);

		text.Should().Contain("u1").And.Contain("echo/shout").And.Contain("result: SILK").And.Contain("one").And.Contain("u2").And.Contain("two");
		text.Should().Contain("max_turns");
		text.IndexOf("u1", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("u2", StringComparison.Ordinal));
	}

	[Test]
	public void The_judge_prompt_describes_the_conversation_and_the_tool_budget_is_shared_across_turns()
	{
		ConversationDriver.JudgePrompt(Spec()).Should().Contain("a careful user").And.Contain("set up cases");
		var big = string.Join("", Enumerable.Repeat("x", JudgeFormat.MaxResultCharacters));
		var turns = Enumerable.Range(0, 40).Select(i => new Turn("u" + i, "a", [Call("t" + i, result: big)])).ToList();

		var text = JudgeFormat.TranscriptText(new Transcript("raw", [], "a", false, null, Turns: turns));

		text.Should().Contain("not shown");
	}

	// ---- claude

	[Test]
	public void A_real_claude_run_gives_its_session_id_and_the_next_turn_carries_the_same_one()
	{
		var one = ClaudeStreamParser.Parse(Fixture("claude/conversation-turn1.stream.jsonl"), 0, "");
		var two = ClaudeStreamParser.Parse(Fixture("claude/conversation-turn2.stream.jsonl"), 0, "");

		one.RunFailed.Should().BeFalse();
		one.FinalAnswer.Should().Be("ok");
		one.SessionId.Should().NotBeNullOrEmpty();
		two.FinalAnswer.Should().Be("PINEAPPLE");
		two.SessionId.Should().Be(one.SessionId, "--resume keeps the session");
	}

	[Test]
	public async Task A_resumed_turn_passes_resume_with_the_session_id_and_a_first_turn_does_not()
	{
		if (OperatingSystem.IsWindows())
			return;
		var fake = Directory.CreateTempSubdirectory("silk-fake-claude-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = Path.Combine(fake.FullName, "claude");
			File.WriteAllText(script, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$SILK_FAKE_DIR/args.txt\"\ncat \"$SILK_FAKE_DIR/stream.jsonl\"\n");
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Fixture("claude/conversation-turn2.stream.jsonl"));
			var env = new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName };
			var runner = new ClaudeRunner(script);
			runner.SupportsConversations.Should().BeTrue();

			await runner.RunAsync(new TrialSpec("p", work.FullName, [], 3, TimeSpan.FromSeconds(30), env), CancellationToken.None);
			File.ReadAllLines(Path.Combine(fake.FullName, "args.txt")).Should().NotContain("--resume");

			await runner.RunAsync(new TrialSpec("p", work.FullName, [], 3, TimeSpan.FromSeconds(30), env, ResumeSessionId: "sess-9"), CancellationToken.None);
			File.ReadAllLines(Path.Combine(fake.FullName, "args.txt")).SkipWhile(a => a != "--resume").Skip(1).First().Should().Be("sess-9");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public void The_claude_chat_reads_the_json_envelope()
	{
		ClaudeCliChat.ReadResult("""{"type":"result","is_error":false,"result":"<done/>"}""").Should().Be("<done/>");
		((Action)(() => ClaudeCliChat.ReadResult("""{"is_error":true,"result":"boom"}"""))).Should().Throw<JudgeFormatException>().WithMessage("*boom*");
		((Action)(() => ClaudeCliChat.ReadResult("not json"))).Should().Throw<JudgeFormatException>();
		((Action)(() => ClaudeCliChat.ReadResult("""{"is_error":false}"""))).Should().Throw<JudgeFormatException>().WithMessage("*no result*");
	}
}
