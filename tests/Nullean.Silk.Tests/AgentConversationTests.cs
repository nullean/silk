using AwesomeAssertions;
using Nullean.Silk.Agents.Codex;
using Nullean.Silk.Agents.Cursor;
using Nullean.Silk.Running;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>
/// Conversations on Codex and Cursor. Both fixtures pairs are real: the secret-word conversation, turn 1 then turn 2 resumed by the session id
/// the first turn reported (Fixtures/README.md). The runners are driven against fake scripts that record how they were called.
/// </summary>
public class AgentConversationTests
{
	private const string Fake = "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$SILK_FAKE_DIR/args.txt\"\ncat \"$SILK_FAKE_DIR/stream.jsonl\"\n";

	private static string[] Args(DirectoryInfo fake) => File.ReadAllLines(Path.Combine(fake.FullName, "args.txt"));

	private static TrialSpec Spec(string work, string fake, string? resume = null, bool keep = false) =>
		new("p", work, [], 3, TimeSpan.FromSeconds(30), new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake }, ResumeSessionId: resume, KeepSession: keep);

	private static string MakeScript(DirectoryInfo dir, string name, string stream)
	{
		var path = Path.Combine(dir.FullName, name);
		File.WriteAllText(path, Fake);
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		File.WriteAllText(Path.Combine(dir.FullName, "stream.jsonl"), stream);
		return path;
	}

	// ---- codex

	[Test]
	public void A_real_codex_thread_reports_its_id_and_the_resumed_turn_carries_the_same_one()
	{
		var one = CodexStreamParser.Parse(Fixture("codex/conversation-turn1.stream.jsonl"), 0, "");
		var two = CodexStreamParser.Parse(Fixture("codex/conversation-turn2.stream.jsonl"), 0, "");

		one.RunFailed.Should().BeFalse();
		one.FinalAnswer.Should().Be("ok");
		one.SessionId.Should().NotBeNullOrEmpty();
		two.FinalAnswer.Should().Be("PINEAPPLE");
		two.SessionId.Should().Be(one.SessionId, "resume keeps the thread");
	}

	[Test]
	public void A_codex_stream_with_no_thread_started_event_has_no_session_id()
	{
		var lines = Fixture("codex/conversation-turn1.stream.jsonl").Split('\n').Where(l => !l.Contains("thread.started", StringComparison.Ordinal));

		CodexStreamParser.Parse(string.Join('\n', lines), 0, "").SessionId.Should().BeNull();
	}

	[Test]
	public async Task A_codex_first_turn_keeps_its_session_and_a_later_one_resumes_it_with_the_exec_options_before_resume()
	{
		if (OperatingSystem.IsWindows())
			return;
		var fake = Directory.CreateTempSubdirectory("silk-fake-codex-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var runner = new CodexRunner(MakeScript(fake, "codex", Fixture("codex/conversation-turn2.stream.jsonl")));
			runner.SupportsConversations.Should().BeTrue();

			await runner.RunAsync(Spec(work.FullName, fake.FullName), CancellationToken.None);
			Args(fake).Should().Contain("--ephemeral", "a one-shot run leaves no session behind");

			await runner.RunAsync(Spec(work.FullName, fake.FullName, keep: true), CancellationToken.None);
			Args(fake).Should().NotContain("--ephemeral").And.NotContain("resume", "the first turn of a conversation starts a thread that must outlive it");

			await runner.RunAsync(Spec(work.FullName, fake.FullName, "thread-9"), CancellationToken.None);
			Args(fake).Should().NotContain("--ephemeral", "a thread that is resumed was kept, whatever else the spec says");

			await runner.RunAsync(Spec(work.FullName, fake.FullName, "thread-9", true), CancellationToken.None);
			var args = Args(fake);
			args.Should().NotContain("--ephemeral");
			args.TakeLast(3).Should().Equal("resume", "thread-9", "p");
			args
				.Select((a, i) => (a, i))
				.Single(x => x.a == "resume")
				.i
				.Should()
				.BeGreaterThan(Array.IndexOf(args, "--approve-for-me"), "resume takes none of these options");
			args.SkipWhile(a => a != "-C").Skip(1).First().Should().Contain(Path.GetFileName(work.FullName));
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	// ---- cursor

	[Test]
	public void A_real_cursor_chat_reports_its_session_and_the_resumed_turn_carries_the_same_one()
	{
		var one = CursorStreamParser.Parse(Fixture("cursor/conversation-turn1.stream.jsonl"), 0, "");
		var two = CursorStreamParser.Parse(Fixture("cursor/conversation-turn2.stream.jsonl"), 0, "");

		one.RunFailed.Should().BeFalse();
		one.FinalAnswer.Should().Be("ok");
		one.SessionId.Should().NotBeNullOrEmpty();
		two.FinalAnswer.Should().Be("PINEAPPLE");
		two.SessionId.Should().Be(one.SessionId, "--resume keeps the chat");
	}

	[Test]
	public void A_cursor_stream_with_no_session_id_has_none()
	{
		var stripped = System.Text.RegularExpressions.Regex.Replace(Fixture("cursor/conversation-turn1.stream.jsonl"), "\"session_id\":\"[^\"]*\"", "\"x\":1");

		CursorStreamParser.Parse(stripped, 0, "").SessionId.Should().BeNull();
	}

	[Test]
	public async Task A_cursor_later_turn_passes_resume_with_the_session_id_and_a_first_turn_does_not()
	{
		if (OperatingSystem.IsWindows())
			return;
		var fake = Directory.CreateTempSubdirectory("silk-fake-cursor-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var runner = new CursorRunner(MakeScript(fake, "cursor-agent", Fixture("cursor/conversation-turn2.stream.jsonl")));
			runner.SupportsConversations.Should().BeTrue();

			await runner.RunAsync(Spec(work.FullName, fake.FullName), CancellationToken.None);
			Args(fake).Should().NotContain("--resume");

			await runner.RunAsync(Spec(work.FullName, fake.FullName, "chat-9", true), CancellationToken.None);
			var args = Args(fake);
			args.SkipWhile(a => a != "--resume").Skip(1).First().Should().Be("chat-9");
			args.Should().EndWith("p");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	// ---- the conversation driver

	[Test]
	public async Task The_conversation_driver_asks_every_turn_to_keep_its_session_and_resumes_with_what_the_agent_reported()
	{
		var seen = new List<TrialSpec>();
		var agent = new RecordingAgent(spec =>
		{
			seen.Add(spec);
			return Run([]) with { SessionId = "s-1", FinalAnswer = "ok" };
		});
		var spec = new Nullean.Silk.Model.ConversationSpec("p", "g", null, ["one", "two"], 2, null, null);

		await ConversationDriver.RunAsync(agent, new NoSimulator(), spec, Spec("/tmp", "/tmp"), TextWriter.Null, CancellationToken.None);

		seen.Select(s => s.ResumeSessionId).Should().Equal(null, "s-1");
		seen.Should().OnlyContain(s => s.KeepSession);
	}

	private sealed class RecordingAgent(Func<TrialSpec, Nullean.Silk.Transcripts.Transcript> run) : IAgentRunner
	{
		public string Name => "recording";

		public bool SupportsConversations => true;

		public Task<Nullean.Silk.Transcripts.Transcript> RunAsync(TrialSpec spec, CancellationToken cancellationToken) => Task.FromResult(run(spec));
	}

	private sealed class NoSimulator : IUserSimulator
	{
		public Task<SimulatedUser> NextAsync(
			Nullean.Silk.Model.ConversationSpec spec,
			IReadOnlyList<Nullean.Silk.Transcripts.Turn> turns,
			CancellationToken cancellationToken
		) => throw new InvalidOperationException("the script covers every turn");
	}
}
