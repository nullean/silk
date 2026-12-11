using System.Net.Http;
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
			return await cli.FreshnessAsync([skill], agent, url, null, 10, 60, model, CancellationToken.None, context);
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

	// ---- accepted findings and several skills

	private static FreshnessFinding Stale(string claim) => new(claim, "SKILL.md", null, FreshnessVerdict.Stale, "docs say otherwise here", "", null);

	[Test]
	public void Accepted_findings_are_read_from_a_json_array_and_each_needs_a_claim_and_a_reason()
	{
		var list = FreshnessCheck.LoadAccepted("""[{"skill":"a","claim_contains":"elastic es","reason":"alias"},{"claim_contains":"x","reason":"y"}]""");

		list.Should().Equal(new AcceptedFinding("a", "elastic es", "alias"), new AcceptedFinding(null, "x", "y"));
		foreach (var bad in new[] { "{}", "not json", """[1]""", """[{"reason":"r"}]""", """[{"claim_contains":"c"}]""" })
			((Action)(() => FreshnessCheck.LoadAccepted(bad))).Should().Throw<FormatException>(bad);
	}

	[Test]
	public void An_accepted_finding_marks_matching_stale_claims_of_its_skill_only()
	{
		List<AcceptedFinding> accepted = [new("kibana-cases", "ELASTIC   es", "alias"), new(null, "any skill", "everywhere")];
		var findings = new List<FreshnessFinding>
		{
			Stale("Uses `elastic es count`"),
			Stale("Something else"),
			new("elastic es but current", "SKILL.md", null, FreshnessVerdict.Current, "docs agree with this", "", null),
			Stale("matches any skill here"),
		};

		var applied = FreshnessCheck.ApplyAccepted("kibana-cases", findings, accepted);
		var other = FreshnessCheck.ApplyAccepted("other", findings, accepted);

		applied.Select(f => f.Accepted).Should().Equal("alias", null, null, "everywhere");
		other.Select(f => f.Accepted).Should().Equal(null, null, null, "everywhere");
		FreshnessCheck.ApplyAccepted("kibana-cases", findings, []).Should().BeSameAs(findings);
	}

	[Test]
	public void Accepted_claims_are_reported_apart_from_stale_ones()
	{
		var findings = new List<FreshnessFinding> { Stale("a") with { Accepted = "known alias" }, Stale("b") };

		var report = FreshnessCheck.Render("s", findings);
		var json = FreshnessCheck.ToJson("s", findings);

		report.Should().Contain("**1 stale**, 1 accepted, 0 current, 0 unverifiable (2 claims checked)").And.Contain("accepted: known alias");
		((int)json["stale"]!, (int)json["accepted"]!).Should().Be((1, 1));
	}

	[Test]
	public void The_summary_says_all_current_or_ranks_skills_by_stale_claims_and_names_failed_runs()
	{
		var clean = new SkillFreshness("a", 0, [new("c", "SKILL.md", null, FreshnessVerdict.Current, "docs agree with this", "", null)]);
		FreshnessCheck.RenderSummary([clean, clean with { Name = "b" }]).Should().Contain("All 2 skills are current");

		var summary = FreshnessCheck.RenderSummary([clean, new SkillFreshness("worse", 1, [Stale("x"), Stale("y")]), new SkillFreshness("broken", 3, null)]);

		FreshnessCheck.RenderSummary([clean, new SkillFreshness("broken", 3, null)]).Should().NotContain("are current").And.Contain("1 could not be checked");
		summary.Should().Contain("1 of 3 skills have stale claims (2 in all), 1 could not be checked.").And.Contain("| broken | run failed |");
		summary.IndexOf("| worse |", StringComparison.Ordinal).Should().BeLessThan(summary.IndexOf("| a |", StringComparison.Ordinal));
		summary.IndexOf("| a |", StringComparison.Ordinal).Should().BeLessThan(summary.IndexOf("| broken |", StringComparison.Ordinal));
		FreshnessCheck.SummaryJson([clean, new SkillFreshness("broken", 3, null)])["skills"]!.AsArray()[1]!["failed"]!.GetValue<bool>().Should().BeTrue();
	}

	private sealed class Many : IDisposable
	{
		public Many(params string[] skills)
		{
			Dir = Directory.CreateTempSubdirectory("silk-fresh-many-");
			foreach (var skill in skills)
			{
				var folder = Directory.CreateDirectory(Path.Combine(Dir.FullName, skill));
				File.WriteAllText(Path.Combine(folder.FullName, "SKILL.md"), "# " + skill);
			}
		}

		public DirectoryInfo Dir { get; }

		public StringWriter Out { get; } = new();

		public StringWriter Err { get; } = new();

		public List<string> Prompts { get; } = [];

		public int MostAtOnce { get; private set; }

		private int running;

		public async Task<int> Fresh(
			string[] skills,
			Func<string, Transcript> reply,
			string? accepted = null,
			int parallel = 1,
			string? output = null,
			string? sarif = null,
			bool sarifUnverifiable = false,
			Func<string, string?>? environment = null,
			string checkLinks = "elastic",
			Func<HttpMessageHandler>? links = null,
			string? patch = null
		)
		{
			var cli = new SilkCli(
				Out,
				Err,
				Dir.FullName,
				environment ?? (_ => null),
				_ => new FakeAgent(spec =>
				{
					lock (Prompts)
						Prompts.Add(spec.Prompt);
					var now = Interlocked.Increment(ref running);
					lock (Prompts)
						MostAtOnce = Math.Max(MostAtOnce, now);
					Thread.Sleep(150);
					Interlocked.Decrement(ref running);
					return reply(spec.Prompt);
				}),
				_ => new FakeJudge(true),
				createLinkHandler: links
			);
			return await cli.FreshnessAsync(
				skills,
				"fake",
				"https://docs.test/_mcp/",
				output,
				10,
				60,
				null,
				CancellationToken.None,
				null,
				accepted,
				parallel,
				sarif,
				sarifUnverifiable,
				checkLinks,
				patch
			);
		}

		public string Path_(params string[] parts) => Path.Combine([Dir.FullName, ".silk", "freshness", .. parts]);

		public void Dispose() => Dir.Delete(true);
	}

	private static Transcript StaleFor(string prompt) => Reply(Answer("stale", "Limited to 100 items per page.", prefix: "for " + prompt + "\n"), Docs(Page));

	[Test]
	public async Task Several_skills_get_a_folder_each_and_a_summary_and_the_worst_exit_code_wins()
	{
		using var env = new Many("alpha", "beta", "gamma");

		var code = await env.Fresh(
			["alpha", "beta", "gamma"],
			prompt => prompt.Contains("`beta`", StringComparison.Ordinal)
				? Reply("no json at all")
				: prompt.Contains("`gamma`", StringComparison.Ordinal) ? new Transcript("raw", [], null, true, "boom") : StaleFor(prompt)
		);

		code.Should().Be(3, env.Err.ToString());
		File.Exists(env.Path_("alpha", "freshness.json")).Should().BeTrue();
		File.Exists(env.Path_("alpha", "transcript.json")).Should().BeTrue();
		var summary = File.ReadAllText(env.Path_("summary.md"));
		summary.Should().Contain("| alpha | 1 |").And.Contain("| gamma | run failed |");
		env.Err.ToString().Should().Contain("gamma: the agent run failed").And.Contain("beta: could not read");
		JsonNode.Parse(File.ReadAllText(env.Path_("summary.json")))!["skills"]!.AsArray().Should().HaveCount(3);
	}

	[Test]
	public async Task A_stale_claim_that_is_accepted_does_not_fail_the_run_but_is_still_reported()
	{
		using var env = new Many("alpha");
		File.WriteAllText(Path.Combine(env.Dir.FullName, "ok.json"), """[{"claim_contains":"perPage","reason":"known"}]""");

		var code = await env.Fresh(["alpha"], StaleFor, accepted: "ok.json");

		code.Should().Be(0, env.Err.ToString());
		File.ReadAllText(env.Path_("alpha", "freshness.json")).Should().Contain("\"accepted\": \"known\"");
		env.Out.ToString().Should().Contain("1 accepted");
	}

	[Test]
	public async Task Skills_run_in_parallel_up_to_the_limit_and_one_at_a_time_by_default()
	{
		using var serial = new Many("a", "b", "c");
		await serial.Fresh(["a", "b", "c"], StaleFor);
		serial.MostAtOnce.Should().Be(1);

		using var par = new Many("a", "b", "c");
		await par.Fresh(["a", "b", "c"], StaleFor, parallel: 2);
		par.MostAtOnce.Should().Be(2);
		par.Prompts.Should().HaveCount(3);
	}

	[Test]
	public async Task Skills_with_the_same_folder_name_are_told_apart_by_their_parent_folder()
	{
		using var env = new Many("cloud/onboarding", "elasticsearch/onboarding", "kibana/cases");

		await env.Fresh(["cloud/onboarding", "elasticsearch/onboarding", "kibana/cases"], StaleFor);

		File.Exists(env.Path_("cloud-onboarding", "freshness.json")).Should().BeTrue();
		File.Exists(env.Path_("elasticsearch-onboarding", "freshness.json")).Should().BeTrue();
		File.Exists(env.Path_("cases", "freshness.json")).Should().BeTrue();
	}

	[Test]
	public async Task A_single_skill_writes_no_summary_and_bad_arguments_are_usage_errors()
	{
		using var env = new Many("alpha");
		(await env.Fresh(["alpha"], StaleFor)).Should().Be(1);
		File.Exists(env.Path_("alpha", "freshness.json")).Should().BeTrue();
		File.Exists(env.Path_("summary.md")).Should().BeFalse();

		File.WriteAllText(Path.Combine(env.Dir.FullName, "bad.json"), "{}");
		(await env.Fresh(["alpha"], StaleFor, accepted: "bad.json")).Should().Be(2);
		(await env.Fresh(["alpha"], StaleFor, accepted: "missing.json")).Should().Be(2);
		(await env.Fresh(["alpha"], StaleFor, parallel: 0)).Should().Be(2);
		(await env.Fresh([], StaleFor)).Should().Be(2);
		(await env.Fresh(["alpha", "nope"], StaleFor)).Should().Be(2);
		env.Err.ToString().Should().Contain("--accepted").And.Contain("--parallel").And.Contain("no SKILL.md");
	}

	[Test]
	public async Task The_sarif_file_holds_the_stale_claims_of_every_skill_at_the_place_they_are_in()
	{
		using var env = new Many("alpha", "beta");
		File.WriteAllText(Path.Combine(env.Dir.FullName, "alpha", "SKILL.md"), "# a\nLimited to 100 items per page\n");

		var code = await env.Fresh(
			["alpha", "beta"],
			p => Reply(
				Answer("stale", "Limited to 100 items per page.", prefix: "x\n").Replace("perPage is limited to 100", "`Limited to 100 items per page`"),
				Docs(Page)
			),
			sarif: "out/f.sarif"
		);

		code.Should().Be(1, env.Err.ToString());
		var log = JsonNode.Parse(File.ReadAllText(Path.Combine(env.Dir.FullName, "out", "f.sarif")))!;
		var results = log["runs"]![0]!["results"]!.AsArray();
		results.Should().HaveCount(2);
		var alpha = results.Single(r => r!["properties"]!["skill"]!.GetValue<string>() == "alpha")!;
		alpha["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]!.GetValue<string>().Should().Be("alpha/SKILL.md");
		alpha["locations"]![0]!["physicalLocation"]!["region"]!["startLine"]!.GetValue<int>().Should().Be(2);
	}

	[Test]
	public async Task In_github_actions_annotations_go_to_standard_output_and_the_report_to_the_step_summary_and_elsewhere_neither()
	{
		using var env = new Many("alpha");
		var summary = Path.Combine(env.Dir.FullName, "step-summary.md");

		string? Env(string name) => name switch
		{
			"GITHUB_ACTIONS" => "true",
			"GITHUB_WORKSPACE" => env.Dir.FullName,
			"GITHUB_STEP_SUMMARY" => summary,
			_ => null,
		};

		await env.Fresh(["alpha"], StaleFor, environment: Env);

		env.Out.ToString().Should().Contain("::error file=alpha/SKILL.md,line=1,title=silk freshness%3A alpha is stale::");
		File.ReadAllText(summary).Should().Contain("# Freshness: alpha");

		using var plain = new Many("alpha");
		await plain.Fresh(["alpha"], StaleFor);
		plain.Out.ToString().Should().NotContain("::error");
	}

	private static Func<string, Transcript> NoFindings => _ => Reply("```json\n{\"findings\":[]}\n```");

	private static void LinkSkill(Many env) =>
		File.WriteAllText(
			Path.Combine(env.Dir.FullName, "alpha", "SKILL.md"),
			"# a\nSee https://www.elastic.co/docs/gone and https://www.elastic.co/docs/old and https://www.elastic.co/docs/fine and https://example.com/other\n"
		);

	private static HttpResponseMessage LinkPage(Uri u) => u.AbsolutePath switch
	{
		"/docs/gone" => SourceLinksTests.Status(System.Net.HttpStatusCode.NotFound),
		"/docs/old" => SourceLinksTests.Status(System.Net.HttpStatusCode.MovedPermanently, "/docs/new"),
		_ => SourceLinksTests.Status(System.Net.HttpStatusCode.OK),
	};

	[Test]
	public async Task A_gone_source_fails_the_run_a_moved_one_does_not_and_the_agent_is_told_the_cited_pages()
	{
		using var env = new Many("alpha");
		LinkSkill(env);
		var handler = new SourceLinksTests.Handler(LinkPage);

		var code = await env.Fresh(["alpha"], NoFindings, links: () => handler);

		code.Should().Be(1, env.Err.ToString());
		var report = File.ReadAllText(env.Path_("alpha", "freshness.md"));
		report
			.Should()
			.Contain("**1 stale**, 1 moved")
			.And
			.Contain("cites the source `https://www.elastic.co/docs/gone`")
			.And
			.Contain("moved to https://www.elastic.co/docs/new");
		handler.Seen.Select(u => u.Host).Should().NotContain("example.com");
		env.Prompts.Single().Should().Contain("- https://www.elastic.co/docs/gone").And.Contain("- https://www.elastic.co/docs/fine");
	}

	[Test]
	public async Task Link_checking_can_cover_every_host_or_be_turned_off_and_an_unknown_choice_is_a_usage_error()
	{
		using var env = new Many("alpha");
		LinkSkill(env);
		var all = new SourceLinksTests.Handler(LinkPage);
		await env.Fresh(["alpha"], NoFindings, checkLinks: "all", links: () => all);
		all.Seen.Select(u => u.Host).Should().Contain("example.com");

		var none = new SourceLinksTests.Handler(LinkPage);
		(await env.Fresh(["alpha"], NoFindings, checkLinks: "none", links: () => none)).Should().Be(0);
		none.Seen.Should().BeEmpty();

		(await env.Fresh(["alpha"], NoFindings, checkLinks: "some")).Should().Be(2);
		env.Err.ToString().Should().Contain("--check-links 'some'");
	}

	[Test]
	public async Task A_gone_source_can_be_accepted_like_any_stale_claim()
	{
		using var env = new Many("alpha");
		LinkSkill(env);
		File.WriteAllText(Path.Combine(env.Dir.FullName, "ok.json"), """[{"claim_contains":"docs/gone","reason":"removed on purpose"}]""");

		var code = await env.Fresh(["alpha"], NoFindings, accepted: "ok.json", links: () => new SourceLinksTests.Handler(LinkPage));

		code.Should().Be(0, env.Err.ToString());
	}

	private static Transcript StaleWithEdit(string file, string old, string @new) =>
		Reply(
			"```json\n" + new JsonObject
			{
				["findings"] = new JsonArray(new JsonObject
				{
					["claim"] = "the limit",
					["location"] = "SKILL.md",
					["verdict"] = "stale",
					["quote"] = "Limited to 100 items per page.",
					["suggested_edit"] = new JsonObject { ["file"] = file, ["old"] = old, ["new"] = @new },
				}),
			}.ToJsonString() + "\n```",
			Docs(Page)
		);

	[Test]
	public async Task The_patch_holds_the_checked_edits_and_the_skill_itself_is_never_touched()
	{
		using var env = new Many("alpha");
		var skillFile = Path.Combine(env.Dir.FullName, "alpha", "SKILL.md");
		File.WriteAllText(skillFile, "# a\nThe limit is 500 items.\nend\n");

		var code = await env.Fresh(["alpha"], _ => StaleWithEdit("SKILL.md", "The limit is 500 items.", "The limit is 100 items."), patch: "out/fix.patch");

		code.Should().Be(1, env.Err.ToString());
		var patch = File.ReadAllText(Path.Combine(env.Dir.FullName, "out", "fix.patch"));
		patch.Should().Contain("--- a/alpha/SKILL.md").And.Contain("-The limit is 500 items.").And.Contain("+The limit is 100 items.");
		env.Out.ToString().Should().Contain("1 suggested edit(s) in 1 file(s)").And.Contain("git apply out/fix.patch");
		File.ReadAllText(skillFile).Should().Be("# a\nThe limit is 500 items.\nend\n");
		File.ReadAllText(env.Path_("alpha", "freshness.json")).Should().Contain("\"suggested_edit\"");
	}

	[Test]
	public async Task An_edit_that_does_not_check_out_is_dropped_with_a_note_and_an_empty_patch_says_so()
	{
		using var env = new Many("alpha");
		File.WriteAllText(Path.Combine(env.Dir.FullName, "alpha", "SKILL.md"), "# a\nsome text\n");

		var code = await env.Fresh(["alpha"], _ => StaleWithEdit("SKILL.md", "text that is not in the skill", "x"), patch: "fix.patch");

		code.Should().Be(1, env.Err.ToString());
		File.ReadAllText(Path.Combine(env.Dir.FullName, "fix.patch")).Should().BeEmpty();
		env.Out.ToString().Should().Contain("no edits suggested");
		File.ReadAllText(env.Path_("alpha", "freshness.json")).Should().Contain("its old text is not in SKILL.md");
	}
}
