using System.Net;
using AwesomeAssertions;
using Nullean.Silk.Freshness;

namespace Nullean.Silk.Tests;

public class SourceLinksTests
{
	internal sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
	{
		public List<Uri> Seen { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			lock (Seen)
				Seen.Add(request.RequestUri!);
			return Task.FromResult(respond(request.RequestUri!));
		}
	}

	internal static HttpResponseMessage Status(HttpStatusCode code, string? location = null)
	{
		var r = new HttpResponseMessage(code);
		if (location is not null)
			r.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
		return r;
	}

	private static async Task<IReadOnlyList<LinkResult>> Check(Func<Uri, HttpResponseMessage> respond, params string[] urls)
	{
		using var http = new HttpClient(new Handler(respond));
		return await SourceLinks.CheckAsync([.. urls.Select(u => new SourceLink(u, "SKILL.md", 1))], http, 4, CancellationToken.None);
	}

	private static string Skill(string skill, string? api = null)
	{
		var dir = Directory.CreateTempSubdirectory("silk-links-");
		File.WriteAllText(Path.Combine(dir.FullName, "SKILL.md"), skill);
		if (api is not null)
		{
			Directory.CreateDirectory(Path.Combine(dir.FullName, "references"));
			File.WriteAllText(Path.Combine(dir.FullName, "references", "api.md"), api);
		}

		return dir.FullName;
	}

	[Test]
	public void Cited_urls_are_found_once_each_at_their_first_use_in_the_skill_and_its_references()
	{
		var dir = Skill(
			"# s\nSee [the docs](https://www.elastic.co/docs/a/b). Also https://www.elastic.co/docs/c, and (https://www.elastic.co/docs/a/b#frag).\nhttps://example.com/x\n",
			"intro\nhttps://www.elastic.co/docs/api/doc/kibana/x.\n"
		);
		try
		{
			var all = SourceLinks.Extract(dir, u => true);
			var elastic = SourceLinks.Extract(dir, SourceLinks.IsElastic);

			all
				.Select(l => (l.Url, l.File, l.Line))
				.Should()
				.Equal(
					("https://www.elastic.co/docs/a/b", "SKILL.md", 2),
					("https://www.elastic.co/docs/c", "SKILL.md", 2),
					("https://example.com/x", "SKILL.md", 3),
					("https://www.elastic.co/docs/api/doc/kibana/x", "references/api.md", 2)
				);
			elastic.Should().HaveCount(3);
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public void A_url_with_a_placeholder_is_not_a_page_and_only_elastic_hosts_count_as_elastic()
	{
		var dir = Skill(
			"https://www.elastic.co/docs/api/{id} https://www.elastic.co/docs/x?q=$VAR https://www.elastic.co/docs/<page> https://my-deployment.{region}.example.elastic.co/x https://<host>.elastic.co/docs $KIBANA https://elastic.co.evil.com/docs https://cloud.elastic.co/api https://ELASTIC.CO/docs\n"
		);
		try
		{
			SourceLinks.Extract(dir, SourceLinks.IsElastic).Select(l => l.Url).Should().Equal("https://cloud.elastic.co/api", "https://ELASTIC.CO/docs");
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[Test]
	public async Task A_page_that_answers_is_ok_a_gone_one_is_broken_and_a_server_error_could_not_be_checked()
	{
		var results = await Check(
			u =>
				u.AbsolutePath switch
				{
					"/ok" => Status(HttpStatusCode.OK),
					"/gone" => Status(HttpStatusCode.NotFound),
					"/removed" => Status(HttpStatusCode.Gone),
					"/mcp" => Status(HttpStatusCode.MethodNotAllowed),
					_ => Status(HttpStatusCode.ServiceUnavailable),
				},
			"https://e.co/ok",
			"https://e.co/gone",
			"https://e.co/removed",
			"https://e.co/mcp",
			"https://e.co/busy"
		);

		results
			.Select(r => (r.Status, r.Http))
			.Should()
			.Equal((LinkStatus.Ok, 200), (LinkStatus.Broken, 404), (LinkStatus.Broken, 410), (LinkStatus.Ok, 405), (LinkStatus.Unreachable, 503));
	}

	[Test]
	public async Task A_redirect_to_another_page_is_moved_but_a_trailing_slash_or_a_fragment_is_the_same_page()
	{
		var results = await Check(
			u =>
				u.AbsolutePath switch
				{
					"/old" => Status(HttpStatusCode.MovedPermanently, "/new/page"),
					"/slash" => Status(HttpStatusCode.Redirect, "https://E.co/slash/"),
					"/hop" => Status(HttpStatusCode.Redirect, "/old"),
					_ => Status(HttpStatusCode.OK),
				},
			"https://e.co/old",
			"https://e.co/slash",
			"https://e.co/hop",
			"https://e.co/fine#section"
		);

		results[0].Should().Match<LinkResult>(r => r.Status == LinkStatus.Moved && r.FinalUrl == "https://e.co/new/page");
		results[1].Status.Should().Be(LinkStatus.Ok);
		results[2].Should().Match<LinkResult>(r => r.Status == LinkStatus.Moved && r.FinalUrl == "https://e.co/new/page");
		results[3].Status.Should().Be(LinkStatus.Ok);
	}

	[Test]
	public async Task Network_failures_loops_and_redirects_to_a_gone_page_are_reported_as_what_they_are()
	{
		var results = await Check(
			u =>
				u.AbsolutePath switch
				{
					"/loop" => Status(HttpStatusCode.Redirect, "/loop2"),
					"/loop2" => Status(HttpStatusCode.Redirect, "/loop"),
					"/dead-end" => Status(HttpStatusCode.Redirect, "/gone"),
					"/gone" => Status(HttpStatusCode.NotFound),
					"/slow" => throw new TaskCanceledException("t"),
					_ => throw new HttpRequestException("name not resolved"),
				},
			"https://e.co/loop",
			"https://e.co/dead-end",
			"https://e.co/slow",
			"https://e.co/nope"
		);

		results[0].Should().Match<LinkResult>(r => r.Status == LinkStatus.Unreachable && r.Detail!.Contains("redirects"));
		results[1].Status.Should().Be(LinkStatus.Broken);
		results[2].Should().Match<LinkResult>(r => r.Status == LinkStatus.Unreachable && r.Detail == "timed out");
		results[3].Should().Match<LinkResult>(r => r.Status == LinkStatus.Unreachable && r.Detail == "name not resolved");
	}

	[Test]
	public async Task Only_the_pages_that_are_not_fine_become_findings_with_the_verdict_that_fits()
	{
		var link = new SourceLink("https://e.co/a", "references/api.md", 7);
		var findings = SourceLinks.ToFindings([
			new LinkResult(link, LinkStatus.Ok, 200, null, null),
			new LinkResult(link, LinkStatus.Broken, 404, null, "HTTP 404"),
			new LinkResult(link, LinkStatus.Moved, 200, "https://e.co/b", "redirected"),
			new LinkResult(link, LinkStatus.Unreachable, null, null, "timed out"),
		]);

		await Task.CompletedTask;
		findings.Select(f => f.Verdict).Should().Equal(FreshnessVerdict.Stale, FreshnessVerdict.Moved, FreshnessVerdict.Unverifiable);
		findings[0]
			.Should()
			.Match<FreshnessFinding>(
				f => f.Claim.Contains("`https://e.co/a`") && f.Location == "references/api.md" && f.Explanation.Contains("404") && f.Quote ==
					null && f.Note!.Contains("not by the agent")
			);
		findings[1].Should().Match<FreshnessFinding>(f => f.DocUrl == "https://e.co/b" && f.Explanation.Contains("moved to https://e.co/b"));
		findings[2].Explanation.Should().Contain("timed out");
	}

	[Test]
	public void The_prompt_lists_the_cited_pages_to_read_first_and_says_nothing_when_there_are_none()
	{
		var with = FreshnessCheck.BuildPrompt("s", "skill/s", null, ["https://www.elastic.co/docs/a", "https://www.elastic.co/docs/b"]);

		with.Should().Contain("cites these documentation pages").And.Contain("- https://www.elastic.co/docs/a").And.Contain("- https://www.elastic.co/docs/b");
		FreshnessCheck.BuildPrompt("s", "skill/s").Should().NotContain("cites these").And.Be(FreshnessCheck.BuildPrompt("s", "skill/s", null, []));
		FreshnessCheck
			.BuildPrompt("s", "skill/s", null, [.. Enumerable.Range(0, 50).Select(i => "https://x/" + i)])
			.Should()
			.Contain("https://x/29")
			.And
			.NotContain("https://x/30");
	}

	[Test]
	public void A_moved_page_is_counted_listed_and_reported_as_a_warning_without_failing_anything()
	{
		FreshnessFinding moved = new(
			"cites the source `https://e.co/a`",
			"SKILL.md",
			"https://e.co/b",
			FreshnessVerdict.Moved,
			null,
			"the page has moved to https://e.co/b.",
			"checked by silk over HTTP, not by the agent."
		);

		FreshnessCheck.Render("s", [moved]).Should().Contain("**0 stale**, 1 moved, 0 current, 0 unverifiable (1 claims checked)").And.Contain("## Moved (1)");
		((int)FreshnessCheck.ToJson("s", [moved])["moved"]!).Should().Be(1);
		FreshnessCheck.RenderSummary([new SkillFreshness("s", 0, [moved])]).Should().Contain("| s | 0 | 0 | 0 | 0 | 1 |");
		var log = FreshnessReports.Sarif([new SkillFreshness("s", 0, [moved])], p => p, false, "1");
		var result = log["runs"]![0]!["results"]![0]!;
		(result["ruleId"]!.GetValue<string>(), result["level"]!.GetValue<string>()).Should().Be(("silk.freshness.moved", "warning"));
		FreshnessReports
			.Annotations([new SkillFreshness("s", 0, [moved])], _ => null)
			.Single()
			.Should()
			.StartWith("::warning ")
			.And
			.Contain("cites a moved page");
	}
}
