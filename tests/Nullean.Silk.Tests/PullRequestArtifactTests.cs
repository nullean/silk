using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Reporting;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class PullRequestArtifactTests
{
	private const string Head = "0123456789abcdef0123456789abcdef01234567";
	private const string Token = "ghs_secrettoken123";

	private const string SuiteYaml =
		"""
		name: pr-suite
		scenarios:
		  - id: one
		    prompt: p
		    success_criteria: c
		""";

	/// <summary>A runner's event file and environment, and a GitHub that answers from a script and records what it was sent.</summary>
	private sealed class Job : IDisposable
	{
		private readonly Dictionary<string, string?> _env = [];

		public Job(string eventName = "pull_request", string headRepo = "o/r", string baseRepo = "o/r")
		{
			Directory = System.IO.Directory.CreateTempSubdirectory("silk-pr-");
			var events = Path.Combine(Directory.FullName, "event.json");
			File.WriteAllText(
				events,
				"{\"pull_request\":{\"number\":7,\"head\":{\"sha\":\"" + Head + "\",\"repo\":{\"full_name\":\"" + headRepo +
					"\"}},\"base\":{\"repo\":{\"full_name\":\"" + baseRepo + "\"}}}}"
			);
			_env["GITHUB_EVENT_NAME"] = eventName;
			_env["GITHUB_EVENT_PATH"] = events;
			_env["GITHUB_REPOSITORY"] = "o/r";
			_env["GITHUB_TOKEN"] = Token;
			SuitePath = Path.Combine(Directory.FullName, "t.silk.yaml");
			File.WriteAllText(SuitePath, SuiteYaml);
			Baseline(passed: false);
		}

		/// <summary>An earlier run of the suite in <c>before/</c>, in which scenario <c>one</c> passed or not.</summary>
		public string Baseline(bool passed)
		{
			var dir = Path.Combine(Directory.FullName, "before");
			System.IO.Directory.CreateDirectory(dir);
			File.WriteAllText(
				Path.Combine(dir, "results.json"),
				"{\"suite\":\"pr-suite\",\"agent\":\"fake\",\"scenarios\":[{\"id\":\"one\",\"outcomes\":[" + (passed ? "true" : "false") + "]}]}"
			);
			return dir;
		}

		/// <summary>Says the job's checkout is the temp folder, as GITHUB_WORKSPACE does on a runner.</summary>
		public void CheckoutIsTheTempFolder() => _env["GITHUB_WORKSPACE"] = Directory.FullName;

		public DirectoryInfo Directory { get; }

		public string SuitePath { get; }

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public List<(HttpMethod Method, string Url, string? Auth, string? Body)> Requests { get; } = [];

		public string PullState { get; set; } = "open";

		public string PullHead { get; set; } = Head;

		public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.OK;

		public HttpStatusCode DeleteStatus { get; set; } = HttpStatusCode.NoContent;

		public Job With(string name, string? value)
		{
			_env[name] = value;
			return this;
		}

		public Task<int> Go(string? prArtifact = "silk", bool pass = true, string? baseline = "before") =>
			new SilkCli(
				Output,
				Error,
				Directory.FullName,
				n => _env.GetValueOrDefault(n),
				n => n == "fake" ? new FakeAgent(_ => Run([Call("shout", "echo")])) : null,
				_ => new FakeJudge(pass),
				createPublishHandler: () => new Github(this)
			).RunAsync(
				SuitePath,
				"fake",
				null,
				Path.Combine(Directory.FullName, "out"),
				new JudgeChoice("cli", null, null),
				null,
				CancellationToken.None,
				prArtifact: prArtifact,
				baseline: baseline
			);

		public void Dispose() => Directory.Delete(true);

		private sealed class Github(Job job) : HttpMessageHandler
		{
			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
				job.Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
				if (request.Method == HttpMethod.Delete)
					return Json(job.DeleteStatus, "{}");
				if (request.Method == HttpMethod.Get)
					return Json(HttpStatusCode.OK, $$$"""{"state":"{{{job.PullState}}}","head":{"sha":"{{{job.PullHead}}}"}}""");
				return job.PutStatus == HttpStatusCode.OK ? Json(HttpStatusCode.OK, "{}") : Json(job.PutStatus, $$"""{"message":"nope {{Token}}"}""");
			}

			private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
				new(code) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
		}
	}

	[Test]
	public async Task A_run_that_got_better_publishes_the_axes_as_an_html_page_tied_to_the_head_commit()
	{
		using var job = new Job();

		var code = await job.Go();

		code.Should().Be(0, job.Error.ToString());
		job.Requests.Select(r => r.Method.Method).Should().Equal("GET", "PUT");
		job.Requests[0].Url.Should().Be("https://api.github.com/repos/o/r/pulls/7");
		var put = job.Requests[1];
		put.Url.Should().Be("https://api.github.com/repos/o/r/pulls/7/artifacts/silk");
		put.Auth.Should().Be($"Bearer {Token}");
		using var body = JsonDocument.Parse(put.Body!);
		body.RootElement.GetProperty("type").GetString().Should().Be("embedded_html");
		body.RootElement.GetProperty("commit_oid").GetString().Should().Be(Head);
		body
			.RootElement
			.GetProperty("body")
			.GetString()
			.Should()
			.StartWith("<!doctype html>")
			.And
			.Contain("pr-suite")
			.And
			.Contain("<h3>Outcome</h3>")
			.And
			.Contain("<td>one</td>")
			.And
			.Contain("+100 pts")
			.And
			.Contain("aria-label=\"silk\"");
		job.Output.ToString().Should().Contain("Published the pull request artifact 'silk' to o/r#7");
	}

	[Test]
	public async Task A_scenario_in_the_page_links_to_its_file_at_the_head_commit_when_the_checkout_is_known()
	{
		using var linked = new Job();
		linked.CheckoutIsTheTempFolder();
		using var unlinked = new Job();

		(await linked.Go()).Should().Be(0, linked.Error.ToString());
		(await unlinked.Go()).Should().Be(0, unlinked.Error.ToString());

		string Page(Job j) => JsonDocument.Parse(j.Requests[1].Body!).RootElement.GetProperty("body").GetString()!;

		Page(linked).Should().Contain($"<a href=\"https://github.com/o/r/blob/{Head}/t.silk.yaml\"").And.Contain(">one</a>");
		Page(unlinked).Should().Contain("<td>one</td>").And.NotContain("/blob/");
	}

	[Test]
	public async Task Without_the_flag_nothing_is_sent()
	{
		using var job = new Job();

		(await job.Go(prArtifact: null, baseline: null)).Should().Be(0);

		job.Requests.Should().BeEmpty();
	}

	[Test]
	public async Task Nothing_that_got_better_publishes_no_artifact_and_removes_the_earlier_one()
	{
		using var job = new Job();
		job.Baseline(passed: true);

		var code = await job.Go();

		code.Should().Be(0, job.Error.ToString());
		job.Requests.Select(r => r.Method.Method).Should().Equal("GET", "DELETE");
		job.Requests[1].Url.Should().Be("https://api.github.com/repos/o/r/pulls/7/artifacts/silk");
		var said = job.Output.ToString();
		said.Should().Contain("Nothing changed and nothing failed").And.Contain("Removed the earlier pull request artifact 'silk'");
	}

	[Test]
	public async Task A_baseline_kept_without_raw_output_or_tool_results_is_still_read()
	{
		// The shape build/dogfood-keep.sh uploads as the baseline: tool calls without their results, and the usage, nothing else.
		using var job = new Job();
		var before = job.Baseline(passed: true);
		File.WriteAllText(
			Path.Combine(before, "one.trial.json"),
			"{\"transcript\":{\"toolCalls\":[{\"id\":\"1\",\"server\":\"echo\",\"name\":\"shout\",\"input\":{\"text\":\"x\"}}],\"usage\":{\"inputTokens\":10,\"outputTokens\":5,\"cachedTokens\":0,\"costUsd\":0.01,\"turns\":2,\"durationMs\":900}}}"
		);

		var code = await job.Go();

		code.Should().Be(0, job.Error.ToString());
		job.Error.ToString().Should().NotContain("trial.json");
	}

	[Test]
	public async Task An_accepted_baseline_folder_is_a_baseline_like_any_run_folder()
	{
		using var job = new Job();
		var accepted = Path.Combine(job.Directory.FullName, "accepted");
		Nullean.Silk.Baselines.BaselineStore.Write(accepted, "pr-suite", null, "one", [new TrialPoint("one", 1, false, null, null, null)]);

		var code = await job.Go(baseline: accepted);

		code.Should().Be(0, job.Error.ToString());
		job.Requests.Select(r => r.Method.Method).Should().Equal("GET", "PUT");
		JsonDocument.Parse(job.Requests[1].Body!).RootElement.GetProperty("body").GetString().Should().Contain("<td>one</td>").And.Contain("+100 pts");
	}

	[Test]
	public async Task A_baseline_trial_file_that_is_not_a_transcript_stops_the_run()
	{
		using var job = new Job();
		var before = job.Baseline(passed: true);
		File.WriteAllText(Path.Combine(before, "one.trial.json"), "{\"transcript\":{\"toolCalls\":[5]}}");

		var code = await job.Go();

		code.Should().NotBe(0);
		job.Error.ToString().Should().Contain("one.trial.json");
	}

	[Test]
	public async Task A_failing_scenario_is_listed_under_failures_even_when_nothing_moved_and_the_exit_code_stays_one()
	{
		using var job = new Job();

		var code = await job.Go(pass: false);

		code.Should().Be(1);
		job.Requests.Select(r => r.Method.Method).Should().Equal("GET", "PUT");
		var page = JsonDocument.Parse(job.Requests[1].Body!).RootElement.GetProperty("body").GetString();
		page.Should().Contain("<h2>Failures</h2>").And.Contain("<td>one</td>").And.Contain("1 scenario failed");
	}

	[Test]
	public async Task When_there_was_no_earlier_artifact_to_remove_nothing_more_is_said()
	{
		using var job = new Job { DeleteStatus = HttpStatusCode.NotFound };
		job.Baseline(passed: true);

		(await job.Go()).Should().Be(0);

		(job.Output.ToString() + job.Error.ToString()).Should().NotContain("Removed").And.NotContain("warning").And.NotContain("refused");
	}

	[Test]
	public async Task A_refused_removal_is_a_warning()
	{
		using var job = new Job { DeleteStatus = HttpStatusCode.Forbidden };
		job.Baseline(passed: true);

		(await job.Go()).Should().Be(0);

		job.Error.ToString().Should().Contain("HTTP 403").And.Contain("removing 'silk'");
	}

	[Test]
	public async Task Without_a_baseline_or_arms_there_is_nothing_to_compare_and_the_run_says_how_to_fix_that()
	{
		using var job = new Job();

		(await job.Go(baseline: null)).Should().Be(0);

		job.Output.ToString().Should().Contain("Nothing changed and nothing failed").And.Contain("--baseline");
		job.Requests.Select(r => r.Method.Method).Should().NotContain("PUT");
	}

	[Test]
	public async Task A_baseline_that_cannot_be_read_stops_the_run_before_an_agent_is_started()
	{
		using var job = new Job();

		var code = await job.Go(baseline: "missing-folder");

		code.Should().Be(2);
		job.Error.ToString().Should().Contain("no such baseline run folder");
		job.Requests.Should().BeEmpty();
		File.Exists(Path.Combine(job.Directory.FullName, "out", "report.md")).Should().BeFalse();
	}

	[Test]
	public async Task Grading_a_saved_run_checks_its_baseline_first_too()
	{
		using var job = new Job();
		var cli = new SilkCli(job.Output, job.Error, job.Directory.FullName, _ => null, _ => null, _ => new FakeJudge(true));

		var code = await cli.GradeAsync(
			job.SuitePath,
			Path.Combine(job.Directory.FullName, "before"),
			null,
			null,
			new JudgeChoice("cli", null, null),
			CancellationToken.None,
			prArtifact: "silk",
			baseline: "missing-folder"
		);

		code.Should().Be(2);
		job.Error.ToString().Should().Contain("no such baseline run folder");
	}

	[Test]
	public async Task A_baseline_without_pr_artifact_is_a_usage_error()
	{
		using var job = new Job();

		(await job.Go(prArtifact: null)).Should().Be(2);

		job.Error.ToString().Should().Contain("pass both, or neither");
	}

	[Test]
	[Arguments("pull_request_target", "o/r", "o/r", "token that can write")]
	[Arguments("push", "o/r", "o/r", "not a pull request")]
	[Arguments("pull_request", "fork/r", "o/r", "from a fork")]
	[Arguments("pull_request", "o/r", "other/r", "base is other/r")]
	public async Task A_job_that_cannot_publish_says_why_sends_nothing_and_keeps_the_exit_code(string eventName, string headRepo, string baseRepo, string why)
	{
		using var job = new Job(eventName, headRepo, baseRepo);

		var code = await job.Go();

		code.Should().Be(0);
		job.Requests.Should().BeEmpty();
		(job.Error.ToString() + job.Output.ToString()).Should().Contain(why);
	}

	[Test]
	public async Task A_closed_pull_request_or_one_that_moved_on_is_not_published_to()
	{
		using var closed = new Job { PullState = "closed" };
		(await closed.Go()).Should().Be(0);
		closed.Requests.Select(r => r.Method.Method).Should().Equal("GET");
		closed.Error.ToString().Should().Contain("is closed");

		using var moved = new Job { PullHead = "fedcba9876543210fedcba9876543210fedcba98" };
		(await moved.Go()).Should().Be(0);
		moved.Requests.Select(r => r.Method.Method).Should().Equal("GET");
		moved.Error.ToString().Should().Contain("moved on to fedcba987654");
	}

	[Test]
	public async Task No_token_or_a_plain_http_api_url_sends_nothing()
	{
		using var noToken = new Job().With("GITHUB_TOKEN", null);
		(await noToken.Go()).Should().Be(0);
		noToken.Requests.Should().BeEmpty();
		noToken.Error.ToString().Should().Contain("GITHUB_TOKEN is not set");

		using var http = new Job().With("GITHUB_API_URL", "http://api.example");
		(await http.Go()).Should().Be(0);
		http.Requests.Should().BeEmpty();
		http.Error.ToString().Should().Contain("not an https URL");
	}

	[Test]
	[Arguments("")]
	[Arguments("-lead")]
	[Arguments("trail-")]
	[Arguments("a/b")]
	public async Task An_invalid_artifact_name_is_refused_before_any_request(string name)
	{
		using var job = new Job();

		(await job.Go(name)).Should().Be(0);

		job.Requests.Should().BeEmpty();
		job.Error.ToString().Should().Contain("not a valid artifact name");
	}

	[Test]
	public async Task A_refusal_from_GitHub_is_a_warning_with_a_hint_and_never_shows_the_token()
	{
		using var job = new Job { PutStatus = HttpStatusCode.Forbidden };

		var code = await job.Go();

		code.Should().Be(0);
		var said = job.Error.ToString() + job.Output.ToString();
		said.Should().Contain("HTTP 403").And.Contain("pull-requests: write");
		said.Should().NotContain(Token);
	}

	[Test]
	public async Task In_GitHub_Actions_a_problem_is_a_warning_annotation()
	{
		using var job = new Job(eventName: "push").With("GITHUB_ACTIONS", "true");

		(await job.Go()).Should().Be(0);

		job.Output.ToString().Should().Contain("::warning title=silk pull request artifact::");
	}
}
