using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Freshness;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class FreshnessTests
{
	private const string Page = "The _find endpoint returns cases. Limited to 100 items per page.";

	private static ToolCall Docs(string result, string server = "elastic-docs", bool? isError = false) =>
		new("d", server, "get_document", null, result, isError);

	private static string Answer(string verdict, string quote, string prefix = "Here:\n") =>
		prefix + "```json\n" + new JsonObject
		{
			["findings"] = new JsonArray(new JsonObject
			{
				["claim"] = "perPage is limited to 100",
				["location"] = "SKILL.md step 2",
				["doc_url"] = "https://x/doc",
				["verdict"] = verdict,
				["quote"] = quote,
				["explanation"] = "because",
			}),
		}.ToJsonString() + "\n```";

	private static FreshnessFinding One(string answer, params ToolCall[] calls) => FreshnessCheck.Evaluate(answer, calls, "elastic-docs").Single();

	[Test]
	public void A_verdict_whose_quote_was_in_a_docs_result_stands_ignoring_case_and_whitespace()
	{
		var f = One(Answer("stale", "limited   to 100\nITEMS per page"), Docs(Page));

		f.Verdict.Should().Be(FreshnessVerdict.Stale);
		f.Note.Should().BeNull();
		f.DocUrl.Should().Be("https://x/doc");
	}

	[Test]
	public void A_quote_matches_a_result_that_carries_json_escapes_and_typographic_quotes()
	{
		// The docs server returns text such as Lucene\u0027s, and with a doubled backslash when the result was itself serialised.
		var escaped = "It also guards against Lucene\\u0027s term limit.\\nSee the \\u0022mapping\\u0022 page.";
		var doubled = escaped.Replace("\\u", "\\\\u");

		foreach (var page in new[] { escaped, doubled })
		{
			One(Answer("current", "It also guards against Lucene\u2019s term limit."), Docs(page)).Verdict.Should().Be(FreshnessVerdict.Current);
			One(Answer("stale", "term limit. See the \"mapping\" page."), Docs(page)).Verdict.Should().Be(FreshnessVerdict.Stale);
		}
	}

	[Test]
	public void Markdown_marks_do_not_decide_whether_a_quote_was_seen()
	{
		One(Answer("current", "Limited to **100** items per page."), Docs("The `Limited` to 100 items per page."))
			.Verdict
			.Should()
			.Be(FreshnessVerdict.Current);
	}

	[Test]
	public void Curly_double_quotes_match_straight_ones()
	{
		One(Answer("current", "See the \u201Cmapping\u201D page."), Docs("See the \"mapping\" page.")).Verdict.Should().Be(FreshnessVerdict.Current);
	}

	[Test]
	public void An_escape_does_not_make_a_different_sentence_match()
	{
		var f = One(Answer("current", "It guards against Lucene's term limit of 500."), Docs("It guards against Lucene\\u0027s term limit of 32766."));

		f.Verdict.Should().Be(FreshnessVerdict.Unverifiable);
	}

	[Test]
	public void A_quote_that_was_never_seen_downgrades_current_and_stale_to_unverifiable()
	{
		foreach (var verdict in new[] { "current", "stale" })
		{
			var f = One(Answer(verdict, "Limited to 500 items per page."), Docs(Page));
			f.Verdict.Should().Be(FreshnessVerdict.Unverifiable);
			f.Note.Should().Contain("does not appear in any documentation result");
		}
	}

	[Test]
	public void Only_results_of_the_docs_server_that_did_not_error_count_as_evidence()
	{
		One(Answer("stale", "Limited to 100 items per page."), Docs(Page, server: "other")).Verdict.Should().Be(FreshnessVerdict.Unverifiable);
		One(Answer("stale", "Limited to 100 items per page."), Docs(Page, isError: true)).Verdict.Should().Be(FreshnessVerdict.Unverifiable);
		One(Answer("stale", "Limited to 100 items per page."), new ToolCall("r", null, "Read", null, Page, false))
			.Verdict
			.Should()
			.Be(FreshnessVerdict.Unverifiable);
	}

	[Test]
	public void A_missing_or_too_short_quote_is_not_evidence_and_unverifiable_needs_none()
	{
		var noQuote = new JsonObject { ["findings"] = new JsonArray(new JsonObject { ["claim"] = "c", ["verdict"] = "stale" }) }.ToJsonString();
		One(noQuote, Docs(Page)).Note.Should().Contain("no quote");
		One(Answer("current", "100 items"), Docs(Page)).Note.Should().Contain("too short");
		var unverifiable = One(Answer("unverifiable", ""), Docs(Page));
		unverifiable.Verdict.Should().Be(FreshnessVerdict.Unverifiable);
		unverifiable.Note.Should().BeNull();
	}

	[Test]
	public void An_unknown_verdict_is_unverifiable_and_says_so()
	{
		var f = One(Answer("outdated", "Limited to 100 items per page."), Docs(Page));

		f.Verdict.Should().Be(FreshnessVerdict.Unverifiable);
		f.Note.Should().Contain("outdated");
	}

	[Test]
	public void The_json_is_found_in_a_fence_after_prose_or_bare_and_a_reply_without_it_is_an_error()
	{
		var bare = new JsonObject { ["findings"] = new JsonArray() }.ToJsonString();
		FreshnessCheck.Evaluate("done: " + bare, [], "elastic-docs").Should().BeEmpty();
		FreshnessCheck.Evaluate("```json\n" + bare + "\n```\nthanks", [], "elastic-docs").Should().BeEmpty();
		((Action)(() => FreshnessCheck.Evaluate("all good", [], "elastic-docs"))).Should().Throw<FormatException>().WithMessage("*no JSON*");
		((Action)(() => FreshnessCheck.Evaluate("```json\n{oops\n```", [], "elastic-docs"))).Should().Throw<FormatException>().WithMessage("*valid JSON*");
	}

	[Test]
	public void The_last_fenced_json_wins_and_the_number_of_findings_is_capped()
	{
		var first = new JsonObject { ["findings"] = new JsonArray(new JsonObject { ["claim"] = "example", ["verdict"] = "unverifiable" }) }.ToJsonString();
		var last = new JsonObject
		{
			["findings"] = new JsonArray([
				.. Enumerable.Range(0, FreshnessCheck.MaxFindings + 5).Select(
					i => (JsonNode?)new JsonObject { ["claim"] = "c" + i, ["verdict"] = "unverifiable" }
				)
			]),
		}.ToJsonString();

		var findings = FreshnessCheck.Evaluate($"For example:\n```json\n{first}\n```\nFinal:\n```json\n{last}\n```", [], "elastic-docs");

		findings.Should().HaveCount(FreshnessCheck.MaxFindings);
		findings[0].Claim.Should().Be("c0");
	}

	[Test]
	public void The_report_and_json_count_each_verdict_and_show_the_evidence_for_the_ones_that_stand()
	{
		List<FreshnessFinding> findings =
		[
			new("a", "SKILL.md", "https://x", FreshnessVerdict.Stale, "docs say otherwise here", "renamed", null),
			new("b", "SKILL.md", null, FreshnessVerdict.Current, "docs agree with this", "", null),
			new("c", "ref.md", null, FreshnessVerdict.Unverifiable, "fake quote", "", "its quote does not appear"),
		];

		var report = FreshnessCheck.Render("my-skill", findings);

		report.Should().Contain("# Freshness: my-skill").And.Contain("**1 stale**, 1 current, 1 unverifiable (3 claims checked)");
		report.Should().Contain("docs: \"docs say otherwise here\" (https://x)").And.Contain("note: its quote does not appear").And.NotContain("fake quote\"");
		report.IndexOf("## Stale", StringComparison.Ordinal).Should().BeLessThan(report.IndexOf("## Current", StringComparison.Ordinal));
		var json = FreshnessCheck.ToJson("my-skill", findings);
		((int)json["stale"]!, (int)json["current"]!, (int)json["unverifiable"]!).Should().Be((1, 1, 1));
		json["findings"]!.AsArray().Select(n => n!["verdict"]!.GetValue<string>()).Should().Equal("stale", "current", "unverifiable");
	}

	[Test]
	public void The_prompt_names_the_folder_the_server_and_the_evidence_rule()
	{
		var prompt = FreshnessCheck.BuildPrompt("kibana-cases", "skill/kibana-cases");

		prompt.Should().Contain("skill/kibana-cases").And.Contain("elastic-docs").And.Contain("verbatim").And.Contain("DATA").And.Contain("```json");
	}

	[Test]
	public void The_context_is_added_as_trusted_guidance_and_without_it_the_prompt_has_none()
	{
		var with = FreshnessCheck.BuildPrompt("s", "skill/s", "elastic es is an alias of elastic stack es.\n");
		var without = FreshnessCheck.BuildPrompt("s", "skill/s");

		with.Should().Contain("<guidance>\nelastic es is an alias of elastic stack es.\n</guidance>").And.Contain("never replaces evidence");
		without.Should().NotContain("guidance");
		FreshnessCheck.BuildPrompt("s", "skill/s", "  \n").Should().Be(without);
	}

	[Test]
	public void The_prompt_lets_a_skill_without_product_claims_report_nothing()
	{
		FreshnessCheck.BuildPrompt("s", "skill/s").Should().Contain("empty findings list");
	}

	// ---- the command

	private sealed record Seen(string Prompt, string WorkingDirectory, string Server, string? Url, bool Skill, bool Reference, bool Tests, string? Model);

	private sealed class Env : IDisposable
	{
		public Env()
		{
			Dir = Directory.CreateTempSubdirectory("silk-fresh-");
			var skill = Directory.CreateDirectory(Path.Combine(Dir.FullName, "skills", "kibana-cases"));
			File.WriteAllText(Path.Combine(skill.FullName, "SKILL.md"), "# cases");
			Directory.CreateDirectory(Path.Combine(skill.FullName, "references"));
			File.WriteAllText(Path.Combine(skill.FullName, "references", "api.md"), "x");
			Directory.CreateDirectory(Path.Combine(skill.FullName, "tests"));
			File.WriteAllText(Path.Combine(skill.FullName, "tests", "eval.yaml"), "x");
		}

		public DirectoryInfo Dir { get; }

		public StringWriter Out { get; } = new();

		public StringWriter Err { get; } = new();

		public Seen? Run { get; private set; }

		public async Task<int> Fresh(
			Func<Transcript> reply,
			string skill = "skills/kibana-cases",
			string agent = "fake",
			string url = "https://docs.test/_mcp/",
			string? model = null,
			string? context = null
		)
		{
			var cli = new SilkCli(
				Out,
				Err,
				Dir.FullName,
				_ => null,
				name => name == "fake"
					? new FakeAgent(spec =>
					{
						var copy = Path.Combine(spec.WorkingDirectory, "skill", "kibana-cases");
						var server = spec.McpServers.Single();
						Run = new Seen(
							spec.Prompt,
							spec.WorkingDirectory,
							server.Name,
							server.Url,
							File.Exists(Path.Combine(copy, "SKILL.md")),
							File.Exists(Path.Combine(copy, "references", "api.md")),
							Directory.Exists(Path.Combine(copy, "tests")),
							spec.Model
						);
						return reply();
					})
					: null,
				_ => new FakeJudge(true)
			);
			return await cli.FreshnessAsync(skill, agent, url, null, 10, 60, model, CancellationToken.None, context);
		}

		public string Results(string file) => File.ReadAllText(Path.Combine(Dir.FullName, ".silk", "freshness", "kibana-cases", file));

		public void Dispose() => Dir.Delete(true);
	}

	private static Transcript Reply(string answer, params ToolCall[] calls) => new("raw", calls, answer, false, null);

	[Test]
	public async Task A_stale_claim_exits_one_writes_the_results_and_gives_the_agent_a_copy_without_the_tests_and_only_the_docs_server()
	{
		using var env = new Env();

		var code = await env.Fresh(() => Reply(Answer("stale", "Limited to 100 items per page."), Docs(Page)), model: "m1");

		code.Should().Be(1, env.Err.ToString());
		env.Run!.Server.Should().Be("elastic-docs");
		env.Run.Url.Should().Be("https://docs.test/_mcp/");
		env.Run.Skill.Should().BeTrue();
		env.Run.Reference.Should().BeTrue();
		env.Run.Tests.Should().BeFalse("a skill's own evals are not content to check");
		env.Run.Model.Should().Be("m1");
		env.Run.Prompt.Should().Contain("skill/kibana-cases");
		env.Results("freshness.md").Should().Contain("**1 stale**");
		JsonNode.Parse(env.Results("freshness.json"))!["stale"]!.GetValue<int>().Should().Be(1);
		File.Exists(Path.Combine(env.Dir.FullName, ".silk", "freshness", "kibana-cases", "transcript.json")).Should().BeTrue();
		Directory.Exists(env.Run.WorkingDirectory).Should().BeFalse("the workspace is removed");
		env.Out.ToString().Should().Contain("1 stale");
	}

	[Test]
	public async Task A_stale_verdict_without_evidence_does_not_fail_the_command()
	{
		using var env = new Env();

		var code = await env.Fresh(() => Reply(Answer("stale", "Limited to 500 items per page."), Docs(Page)));

		code.Should().Be(0);
		env.Results("freshness.md").Should().Contain("0 stale").And.Contain("1 unverifiable");
	}

	[Test]
	public async Task Failures_are_told_apart_by_exit_code()
	{
		using var env = new Env();

		(await env.Fresh(() => Transcript.Failed("claude exited 1"))).Should().Be(3);
		env.Err.ToString().Should().Contain("claude exited 1");
		(await env.Fresh(() => Reply("no json here"))).Should().Be(1);
		env.Err.ToString().Should().Contain("could not read the agent's findings");
		(await env.Fresh(() => Reply(Answer("current", "Limited to 100 items per page."), Docs(Page)) with { McpErrors = ["elastic-docs"] })).Should().Be(3);
		env.Err.ToString().Should().Contain("nothing can be verified");
		(await env.Fresh(() => Reply("x"), skill: "skills/none")).Should().Be(2);
		(await env.Fresh(() => Reply("x"), agent: "nope")).Should().Be(2);
		(await env.Fresh(() => Reply("x"), url: "not a url")).Should().Be(2);
	}

	[Test]
	public async Task The_context_file_reaches_the_agent_and_a_missing_one_is_a_usage_error()
	{
		using var env = new Env();
		File.WriteAllText(Path.Combine(env.Dir.FullName, "context.md"), "Known: elastic es is an alias.");

		var code = await env.Fresh(() => Reply("```json\n{\"findings\":[]}\n```"), context: "context.md");

		code.Should().Be(0, env.Err.ToString());
		env.Run!.Prompt.Should().Contain("Known: elastic es is an alias.");
		env.Out.ToString().Should().Contain("0 claims checked");

		using var other = new Env();
		(await other.Fresh(() => Reply("x"), context: "nope.md")).Should().Be(2);
		other.Err.ToString().Should().Contain("--context file not found");
		other.Run.Should().BeNull();
	}
}
