using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Judging;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

internal sealed class StubHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses) : HttpMessageHandler
{
	public List<(string Url, string Body, HttpRequestMessage Request)> Seen { get; } = [];

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		Seen.Add((request.RequestUri!.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken), request));
		return responses[Math.Min(Seen.Count - 1, responses.Length - 1)](request);
	}

	public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
		new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
}

internal sealed class ScriptedChat(string answer) : IChatClient
{
	public int Calls { get; private set; }

	public string Model => "m";

	public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
	{
		Calls++;
		return Task.FromResult(answer);
	}
}

internal sealed class ThrowingChat(Exception e) : IChatClient
{
	public string Model => "m";

	public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken) => throw e;
}

public class ChatBackendTests
{
	private const string AnthropicOk = """{"stop_reason":"end_turn","content":[{"type":"text","text":"hello "},{"type":"text","text":"world"}]}""";

	[Test]
	public async Task The_anthropic_backend_posts_the_messages_api_with_the_key_in_a_header_and_joins_the_text_blocks()
	{
		var handler = new StubHandler(_ => StubHandler.Json(AnthropicOk));
		var chat = new AnthropicChat(new HttpClient(handler), "sk-secret", "claude-x", "https://example.test/");

		var answer = await chat.CompleteAsync("sys", "usr", CancellationToken.None);

		answer.Should().Be("hello world");
		var (url, body, request) = handler.Seen.Single();
		url.Should().Be("https://example.test/v1/messages");
		request.Headers.GetValues("x-api-key").Should().Equal("sk-secret");
		body.Should().NotContain("sk-secret");
		var json = JsonNode.Parse(body)!;
		json["model"]!.GetValue<string>().Should().Be("claude-x");
		json["system"]!.GetValue<string>().Should().Be("sys");
		json["messages"]![0]!["content"]!.GetValue<string>().Should().Be("usr");
		json["temperature"].Should().BeNull();
	}

	[Test]
	public async Task The_openai_backend_posts_chat_completions_with_a_bearer_key_and_none_when_there_is_no_key()
	{
		var ok = """{"choices":[{"finish_reason":"stop","message":{"content":"hi"}}]}""";
		var handler = new StubHandler(_ => StubHandler.Json(ok));

		(await new OpenAiChat(new HttpClient(handler), "k", "gpt", "http://local/v1").CompleteAsync("s", "u", CancellationToken.None)).Should().Be("hi");
		await new OpenAiChat(new HttpClient(handler), null, "gpt", "http://local/v1").CompleteAsync("s", "u", CancellationToken.None);

		handler.Seen[0].Url.Should().Be("http://local/v1/chat/completions");
		handler.Seen[0].Request.Headers.Authorization!.ToString().Should().Be("Bearer k");
		handler.Seen[1].Request.Headers.Authorization.Should().BeNull();
	}

	[Test]
	public void A_refusal_a_cut_answer_and_an_empty_response_are_distinct_errors()
	{
		var refusal = () => AnthropicChat.ReadAnswer("""{"stop_reason":"refusal","content":[]}""");
		var cut = () => AnthropicChat.ReadAnswer("""{"stop_reason":"max_tokens","content":[{"type":"text","text":"x"}]}""");
		var empty = () => AnthropicChat.ReadAnswer("""{"stop_reason":"end_turn","content":[]}""");
		var length = () => OpenAiChat.ReadAnswer("""{"choices":[{"finish_reason":"length","message":{"content":"x"}}]}""");

		refusal.Should().Throw<JudgeRefusalException>();
		cut.Should().Throw<JudgeTruncatedException>();
		empty.Should().Throw<JudgeFormatException>();
		length.Should().Throw<JudgeTruncatedException>();
	}

	[Test]
	public async Task A_429_is_retried_and_a_persistent_error_reports_status_and_body_but_never_the_key()
	{
		var retried = new StubHandler(_ => StubHandler.Json("{}", HttpStatusCode.TooManyRequests), _ => StubHandler.Json(AnthropicOk));
		(await new AnthropicChat(new HttpClient(retried), "k", "m", retryDelay: TimeSpan.Zero).CompleteAsync("s", "u", CancellationToken.None)).Should().Be(
			"hello world"
		);
		retried.Seen.Should().HaveCount(2);

		var bad = new StubHandler(_ => StubHandler.Json("""{"error":"bad request"}""", HttpStatusCode.BadRequest));
		var act = () => new AnthropicChat(new HttpClient(bad), "sk-secret", "m").CompleteAsync("s", "u", CancellationToken.None);
		var ex = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
		ex.Message.Should().Contain("400").And.Contain("bad request").And.NotContain("sk-secret");
		bad.Seen.Should().HaveCount(1, "a 400 is not transient");
	}
}

public class ChatJudgeTests
{
	private static string Answer(string verdict) =>
		new JsonObject { ["criteria"] = new JsonArray(new JsonObject { ["n"] = 1, ["verdict"] = verdict, ["evidence"] = "NONE" }) }.ToJsonString();

	private static readonly JudgeRequest Request = new("task", ["c"]);

	[Test]
	public async Task It_parses_the_models_answer_into_a_verdict()
	{
		(await new ChatJudge(new ScriptedChat(Answer("pass"))).GradeAsync(Request, Run([]), CancellationToken.None)).Pass.Should().BeTrue();
		(await new ChatJudge(new ScriptedChat(Answer("fail"))).GradeAsync(Request, Run([]), CancellationToken.None)).Pass.Should().BeFalse();
	}

	[Test]
	[Arguments(typeof(HttpRequestException))]
	[Arguments(typeof(JudgeRefusalException))]
	[Arguments(typeof(JudgeTruncatedException))]
	[Arguments(typeof(JudgeFormatException))]
	public async Task A_failure_to_get_an_answer_is_a_failed_verdict_with_the_reason_never_a_pass(Type exception)
	{
		var judge = new ChatJudge(new ThrowingChat((Exception)Activator.CreateInstance(exception, "it broke")!));

		var verdict = await judge.GradeAsync(Request, Run([]), CancellationToken.None);

		verdict.Pass.Should().BeFalse();
		verdict.Reasons.Should().Contain("it broke").And.Contain("m");
	}
}

public class CachedJudgeTests
{
	private static readonly JudgeRequest Request = new("task", ["c"]);

	private static Verdict Ruled(bool pass) => new(pass, "r", [new CriterionResult(1, "c", pass ? CriterionOutcome.Pass : CriterionOutcome.Fail, "ev", true)]);

	private sealed class CountingJudge(Verdict verdict) : IJudge
	{
		public int Calls { get; private set; }

		public Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken)
		{
			Calls++;
			return Task.FromResult(verdict);
		}
	}

	[Test]
	public async Task The_second_identical_grading_comes_from_the_cache_with_every_field_intact()
	{
		var dir = Directory.CreateTempSubdirectory("silk-cache-");
		try
		{
			var inner = new CountingJudge(Ruled(true));
			var judge = new CachedJudge(inner, "j", dir.FullName);

			await judge.GradeAsync(Request, Run([]), CancellationToken.None);
			var second = await judge.GradeAsync(Request, Run([]), CancellationToken.None);

			inner.Calls.Should().Be(1);
			judge.Hits.Should().Be(1);
			second.Should().BeEquivalentTo(Ruled(true));
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task A_failing_criterion_with_evidence_that_was_not_found_keeps_both_when_read_back()
	{
		var dir = Directory.CreateTempSubdirectory("silk-cache-");
		try
		{
			var verdict = new Verdict(false, "r", [new CriterionResult(1, "c", CriterionOutcome.Unknown, "quoted", false)]);
			var judge = new CachedJudge(new CountingJudge(verdict), "j", dir.FullName);
			await judge.GradeAsync(Request, Run([]), CancellationToken.None);

			var back = await judge.GradeAsync(Request, Run([]), CancellationToken.None);

			judge.Hits.Should().Be(1);
			back.Should().BeEquivalentTo(verdict);
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task A_different_judge_prompt_or_transcript_asks_again()
	{
		var dir = Directory.CreateTempSubdirectory("silk-cache-");
		try
		{
			var inner = new CountingJudge(Ruled(true));
			await new CachedJudge(inner, "j1", dir.FullName).GradeAsync(Request, Run([]), CancellationToken.None);
			await new CachedJudge(inner, "j2", dir.FullName).GradeAsync(Request, Run([]), CancellationToken.None);
			await new CachedJudge(inner, "j1", dir.FullName).GradeAsync(new JudgeRequest("task", ["other"]), Run([]), CancellationToken.None);
			await new CachedJudge(inner, "j1", dir.FullName).GradeAsync(Request, Run([Call("t")]), CancellationToken.None);

			inner.Calls.Should().Be(4);
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task A_failed_judging_is_never_cached()
	{
		var dir = Directory.CreateTempSubdirectory("silk-cache-");
		try
		{
			var inner = new CountingJudge(new Verdict(false, "the judge could not be reached"));
			var judge = new CachedJudge(inner, "j", dir.FullName);

			await judge.GradeAsync(Request, Run([]), CancellationToken.None);
			await judge.GradeAsync(Request, Run([]), CancellationToken.None);

			inner.Calls.Should().Be(2);
			Directory.GetFiles(dir.FullName).Should().BeEmpty();
		}
		finally
		{
			dir.Delete(true);
		}
	}

	[Test]
	public async Task A_damaged_entry_is_a_miss_not_a_crash()
	{
		var dir = Directory.CreateTempSubdirectory("silk-cache-");
		try
		{
			var inner = new CountingJudge(Ruled(true));
			var judge = new CachedJudge(inner, "j", dir.FullName);
			await judge.GradeAsync(Request, Run([]), CancellationToken.None);
			foreach (var file in Directory.GetFiles(dir.FullName))
				File.WriteAllText(file, "{ not json");

			(await judge.GradeAsync(Request, Run([]), CancellationToken.None)).Pass.Should().BeTrue();

			inner.Calls.Should().Be(2);
		}
		finally
		{
			dir.Delete(true);
		}
	}
}

public class TranscriptJsonTests
{
	[Test]
	public void A_transcript_survives_a_round_trip_with_every_field()
	{
		var original = new Transcript(
			"raw",
			[new ToolCall("1", "echo", "shout", JsonNode.Parse("""{"text":"silk"}"""), "SILK", false), new ToolCall("2", null, "Bash", null, null, null)],
			"answer",
			true,
			"why",
			new Usage(1, 2, 3, 0.5, 4, TimeSpan.FromMilliseconds(1500)),
			["broken"],
			["warned"]
		);

		var back = TranscriptJson.FromJson(JsonNode.Parse(TranscriptJson.ToJson(original).ToJsonString()));

		back.RawOutput.Should().Be("raw");
		back
			.ToolCalls
			.Select(c => (c.Id, c.Server, c.Name, c.Result, c.IsError))
			.Should()
			.Equal(("1", "echo", "shout", "SILK", false), ("2", null, "Bash", null, null));
		back.ToolCalls[0].Input!["text"]!.GetValue<string>().Should().Be("silk");
		back.ToolCalls[1].Input.Should().BeNull();
		back.FinalAnswer.Should().Be("answer");
		back.RunFailed.Should().BeTrue();
		back.FailureReason.Should().Be("why");
		back.Usage.Should().Be(new Usage(1, 2, 3, 0.5, 4, TimeSpan.FromMilliseconds(1500)));
		back.McpErrors.Should().Equal("broken");
		back.Warnings.Should().Equal("warned");
	}

	[Test]
	public void Something_that_is_not_a_transcript_is_a_format_error()
	{
		var notObject = () => TranscriptJson.FromJson(JsonNode.Parse("[]"));
		var badCall = () => TranscriptJson.FromJson(JsonNode.Parse("""{"toolCalls":[{"id":"1"}]}"""));

		notObject.Should().Throw<FormatException>();
		badCall.Should().Throw<FormatException>();
	}
}

public class JudgeFactoryTests
{
	private static IJudge Make(string kind, string? model = null, string? cache = null, params (string, string)[] env) =>
		JudgeFactory.Create(new JudgeChoice(kind, model, cache), name => env.Where(e => e.Item1 == name).Select(e => e.Item2).FirstOrDefault());

	[Test]
	public void An_api_judge_without_its_credential_or_an_unknown_judge_is_a_usage_error_naming_the_variable()
	{
		var noKey = () => Make("anthropic");
		var noModel = () => Make("openai", env: ("OPENAI_API_KEY", "k"));
		var noOpenAiKey = () => Make("openai", "m");
		var unknown = () => Make("gemini");

		noKey.Should().Throw<InvalidOperationException>().WithMessage("*ANTHROPIC_API_KEY*");
		noModel.Should().Throw<InvalidOperationException>().WithMessage("*--judge-model*");
		noOpenAiKey.Should().Throw<InvalidOperationException>().WithMessage("*OPENAI_API_KEY*");
		unknown.Should().Throw<InvalidOperationException>().WithMessage("*unknown judge*");
	}

	[Test]
	public void The_cache_wraps_the_judge_only_when_asked_for_and_a_keyless_local_endpoint_is_allowed()
	{
		Make("cli").Should().NotBeOfType<CachedJudge>();
		Make("cli", cache: "x").Should().BeOfType<CachedJudge>();
		Make("openai", "m", env: ("OPENAI_BASE_URL", "http://localhost:11434/v1")).Should().BeOfType<ChatJudge>();
	}
}
