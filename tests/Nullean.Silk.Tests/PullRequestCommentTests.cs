using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Reporting;

namespace Nullean.Silk.Tests;

public class PullRequestCommentTests
{
	private const string Head = "0123456789abcdef0123456789abcdef01234567";
	private const string Token = "ghs_secrettoken123";
	private static readonly PullRequestTarget Target = new("o/r", 7, Head, "https://api.github.com");

	private static AxisSummary Suite(string name, string? artifact, params (string Axis, Direction Direction)[] cells) =>
		new(name, "claude", Head, artifact, [.. cells.Select(c => new AxisCell(c.Axis, c.Direction, "h"))]);

	[Test]
	public void The_summary_survives_a_round_trip_through_json()
	{
		var summary = Suite("handling", "silk-handling", ("Outcome", Direction.Better), ("Cost", Direction.Mixed));

		AxisSummary.FromJson(summary.ToJson()).Should().BeEquivalentTo(summary);
		AxisSummary.FromJson(Suite("x", null).ToJson()).Artifact.Should().BeNull();
	}

	[Test]
	public void A_file_that_is_not_a_summary_is_a_format_error()
	{
		var bad = () => AxisSummary.FromJson("""{"suite":"x","axes":[{"axis":"Cost","direction":"sideways"}]}""");

		bad.Should().Throw<FormatException>();
		var notJson = () => AxisSummary.FromJson("nope");
		notJson.Should().Throw<FormatException>();
	}

	[Test]
	public void The_table_lists_every_axis_of_the_docs_in_order_under_its_principle()
	{
		var body = PullRequestComment.Render([Suite("s", null, ("Outcome", Direction.Same))], Target);

		var rows = body
			.Split('\n')
			.Where(l => l.StartsWith("| ", StringComparison.Ordinal))
			.Skip(1)
			.Select(l => l.Split('|')[1].Trim() + "/" + l.Split('|')[2].Trim())
			.ToList();
		rows.Should().Equal(
			"Discovery/Form",
			"Discovery/Trigger",
			"Discovery/Contest",
			"Execution/Handling",
			"Execution/Outcome",
			"Execution/Safety",
			"Value/Uplift",
			"Value/Truth",
			"Value/Cost",
			"Durability/Reliability",
			"Durability/Drift"
		);
		body.Should().StartWith(PullRequestComment.Marker);
	}

	[Test]
	public void An_axis_is_up_down_the_same_mixed_or_not_compared_and_says_in_which_suites()
	{
		var body = PullRequestComment.Render(
			[
				Suite("a", null, ("Outcome", Direction.Better), ("Cost", Direction.Same), ("Drift", Direction.Worse), ("Trigger", Direction.Better)),
				Suite("b", null, ("Outcome", Direction.Worse), ("Cost", Direction.Same), ("Drift", Direction.Worse)),
			],
			Target
		);

		string Row(string axis) => body.Split('\n').Single(l => l.Contains($"| {axis} |", StringComparison.Ordinal));

		Row("Outcome").Should().Contain("↕️ mixed").And.Contain("⬆️ a").And.Contain("⬇️ b");
		Row("Cost").Should().Contain("➖ the same").And.Contain("➖ a · ➖ b");
		Row("Drift").Should().Contain("⬇️ worse");
		Row("Trigger").Should().Contain("⬆️ better").And.Contain("⬆️ a");
		Row("Form").Should().Contain("▫️").And.NotContain("better");
		Row("Truth").Should().Contain("▫️");
	}

	[Test]
	public void Suites_that_published_an_artifact_link_to_the_pull_requests_artifacts_and_others_do_not()
	{
		var body = PullRequestComment.Render(
			[Suite("with", "silk-with", ("Outcome", Direction.Better)), Suite("without", null, ("Outcome", Direction.Better))],
			Target
		);

		const string url = "https://github.com/o/r/pull/7/artifacts/";
		body.Should().Contain($"[⬆️ with]({url})").And.Contain("⬆️ without").And.NotContain("[⬆️ without]");
		body.Should().Contain("`silk-with`").And.Contain($"[open them]({url})");
		PullRequestComment
			.Render([Suite("none", null, ("Outcome", Direction.Same))], Target)
			.Should()
			.Contain("nothing got better")
			.And
			.NotContain("/artifacts/");
	}

	[Test]
	public void A_run_url_is_only_linked_when_it_is_https()
	{
		var suites = new[] { Suite("s", null, ("Outcome", Direction.Same)) };

		PullRequestComment
			.Render(suites, Target, runUrl: "https://github.com/o/r/actions/runs/1")
			.Should()
			.Contain("[Workflow run](https://github.com/o/r/actions/runs/1)");
		PullRequestComment.Render(suites, Target, runUrl: "javascript:alert(1)").Should().NotContain("javascript:");
	}

	[Test]
	public void Suites_that_read_no_axis_have_nothing_to_say()
	{
		PullRequestComment.HasContent([Suite("a", null), Suite("b", null)]).Should().BeFalse();
		PullRequestComment.HasContent([Suite("a", null, ("Cost", Direction.Same))]).Should().BeTrue();
	}

	/// <summary>A GitHub that answers from a script and records what it was sent.</summary>
	private sealed class Github : HttpMessageHandler
	{
		public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];

		public string State { get; set; } = "open";

		public string PullHead { get; set; } = Head;

		public string CommentsJson { get; set; } = "[]";

		public HttpStatusCode WriteStatus { get; set; } = HttpStatusCode.Created;

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
			Requests.Add((request.Method, request.RequestUri!.ToString(), body));
			var url = request.RequestUri.ToString();
			if (request.Method == HttpMethod.Get && url.EndsWith("/pulls/7", StringComparison.Ordinal))
				return Json(HttpStatusCode.OK, "{\"state\":\"" + State + "\",\"head\":{\"sha\":\"" + PullHead + "\"}}");
			if (request.Method == HttpMethod.Get)
				return Json(HttpStatusCode.OK, CommentsJson);
			return WriteStatus == HttpStatusCode.Created || WriteStatus == HttpStatusCode.OK
				? Json(WriteStatus, "{}")
				: Json(WriteStatus, $$"""{"message":"nope {{Token}}"}""");
		}

		private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
			new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
	}

	private static Task<PublishResult> Upsert(Github github) =>
		PullRequestComment.UpsertAsync(new HttpClient(github), Target, PullRequestComment.Marker + "\nbody", Token);

	private static string Comment(long id, string type, string body) => JsonSerializer.Serialize(new { id, body, user = new { type } });

	[Test]
	public async Task The_first_run_creates_the_comment()
	{
		var github = new Github();

		var result = await Upsert(github);

		result.Published.Should().BeTrue(result.Message);
		github.Requests.Select(r => r.Method.Method).Should().Equal("GET", "GET", "POST");
		github.Requests[2].Url.Should().Be("https://api.github.com/repos/o/r/issues/7/comments");
		github.Requests[2].Body.Should().Contain("silk-pr-summary");
	}

	[Test]
	public async Task The_next_run_updates_the_bots_comment_in_place()
	{
		var github = new Github { CommentsJson = "[" + Comment(1, "User", "hi") + "," + Comment(42, "Bot", PullRequestComment.Marker + "\nold") + "]" };

		var result = await Upsert(github);

		result.Published.Should().BeTrue(result.Message);
		github.Requests.Select(r => r.Method.Method).Should().Equal("GET", "GET", "PATCH");
		github.Requests[2].Url.Should().Be("https://api.github.com/repos/o/r/issues/comments/42");
		result.Message.Should().StartWith("Updated");
	}

	[Test]
	public async Task A_persons_comment_that_quotes_the_marker_is_never_overwritten()
	{
		var github = new Github { CommentsJson = "[" + Comment(5, "User", "see " + PullRequestComment.Marker) + "]" };

		var result = await Upsert(github);

		result.Published.Should().BeTrue(result.Message);
		github.Requests.Select(r => r.Method.Method).Should().Equal("GET", "GET", "POST");
	}

	[Test]
	public async Task A_closed_pull_request_or_one_that_moved_on_gets_no_comment()
	{
		var closed = new Github { State = "closed" };
		(await Upsert(closed)).Message.Should().Contain("closed");
		closed.Requests.Should().ContainSingle();

		var moved = new Github { PullHead = "fedcba9876543210fedcba9876543210fedcba98" };
		(await Upsert(moved)).Published.Should().BeFalse();
		moved.Requests.Should().ContainSingle();
	}

	[Test]
	public async Task A_refusal_says_what_to_grant_and_never_shows_the_token()
	{
		var github = new Github { WriteStatus = HttpStatusCode.Forbidden };

		var result = await Upsert(github);

		result.Published.Should().BeFalse();
		result.Message.Should().Contain("HTTP 403").And.Contain("pull-requests: write").And.NotContain(Token);
	}

	private sealed class Job : IDisposable
	{
		public Job()
		{
			Directory = System.IO.Directory.CreateTempSubdirectory("silk-comment-");
			var events = Path.Combine(Directory.FullName, "event.json");
			File.WriteAllText(
				events,
				"{\"pull_request\":{\"number\":7,\"head\":{\"sha\":\"" + Head +
					"\",\"repo\":{\"full_name\":\"o/r\"}},\"base\":{\"repo\":{\"full_name\":\"o/r\"}}}}"
			);
			Env["GITHUB_EVENT_NAME"] = "pull_request";
			Env["GITHUB_EVENT_PATH"] = events;
			Env["GITHUB_REPOSITORY"] = "o/r";
			Env["GITHUB_TOKEN"] = Token;
		}

		public DirectoryInfo Directory { get; }

		public Dictionary<string, string?> Env { get; } = [];

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public Github Github { get; } = new();

		public void Summary(string folder, AxisSummary summary)
		{
			var dir = Path.Combine(Directory.FullName, "in", folder);
			System.IO.Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, AxisSummary.FileName), summary.ToJson());
		}

		public Task<int> Go() =>
			new SilkCli(
				Output,
				Error,
				Directory.FullName,
				n => Env.GetValueOrDefault(n),
				_ => null,
				_ => new FakeJudge(true),
				createPublishHandler: () => Github
			).PullRequestCommentAsync(["in"]);

		public void Dispose() => Directory.Delete(true);
	}

	[Test]
	public async Task The_command_reads_every_suites_summary_and_makes_one_comment()
	{
		using var job = new Job();
		job.Summary("silk-results-a", Suite("a", "silk-a", ("Outcome", Direction.Better)));
		job.Summary("silk-results-b", Suite("b", null, ("Outcome", Direction.Same)));

		var code = await job.Go();

		code.Should().Be(0, job.Error.ToString());
		var post = job.Github.Requests.Single(r => r.Method == HttpMethod.Post);
		post.Body.Should().Contain("a").And.Contain("silk-a");
		JsonDocument.Parse(post.Body!).RootElement.GetProperty("body").GetString().Should().Contain("⬆️ a").And.Contain("➖ b");
	}

	[Test]
	public async Task The_command_comments_nothing_when_no_suite_read_an_axis_or_there_is_no_pull_request()
	{
		using var none = new Job();
		none.Summary("x", Suite("x", null));
		(await none.Go()).Should().Be(0);
		none.Github.Requests.Should().BeEmpty();
		none.Output.ToString().Should().Contain("nothing to comment");

		using var push = new Job();
		push.Summary("x", Suite("x", null, ("Cost", Direction.Same)));
		push.Env["GITHUB_EVENT_NAME"] = "push";
		(await push.Go()).Should().Be(0);
		push.Github.Requests.Should().BeEmpty();
		(push.Output.ToString() + push.Error.ToString()).Should().Contain("no comment was made");
	}

	[Test]
	public async Task The_command_without_a_token_warns_and_exits_zero()
	{
		using var job = new Job();
		job.Summary("x", Suite("x", null, ("Cost", Direction.Same)));
		job.Env["GITHUB_TOKEN"] = null;

		(await job.Go()).Should().Be(0);

		job.Github.Requests.Should().BeEmpty();
		(job.Output.ToString() + job.Error.ToString()).Should().Contain("GITHUB_TOKEN is not set");
	}
}
