using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Baselines;
using Nullean.Silk.Cli;
using Nullean.Silk.Facts;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Judging;

namespace Nullean.Silk.Tests;

/// <summary>
/// Facts and drift: what silk can learn without an agent (a server's tools, a skill's folder, a freshness result), kept beside the
/// accepted baseline and compared in three steps. The inputs are real captures (Fixtures/README.md); the changes made to them are
/// named in each test, and the judge's answers are real answers to silk's own prompt.
/// </summary>
public class FactsTests
{
	private static string Fixture(string path) => Samples.Fixture(path);

	private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));

	// the pair the captured judge answers are about: tool descriptions of Elastic's documentation server, the first as captured
	private const string Original =
		"Retrieves a specific Elastic documentation page by its URL. Use when the user provides a documentation URL, references a known page, or you need the full content and metadata of a specific doc. Returns title, AI summaries, headings, navigation context, and the full body only when includeBody is true. Pass includeBody=true to read the page content; otherwise body is null.";

	private const string Reworded =
		"Fetches one Elastic documentation page by its URL. Use it when the user gives a documentation URL, mentions a page you already know, or you need the complete content and metadata of a particular doc. It returns the title, AI summaries, headings, navigation context, and the full body only if includeBody is true. Pass includeBody=true to read the page content; otherwise body is null.";

	private const string Changed =
		"Retrieves a specific Elastic documentation page by its URL. Use when the user provides a documentation URL, references a known page, or you need the full content and metadata of a specific doc. Returns title, AI summaries, headings, navigation context, and the full body. The includeBody argument is ignored.";

	private const string SearchOriginal =
		"Searches all published Elastic documentation by meaning. Use when the user asks about Elastic product features, needs to find existing docs pages, verify published content, or research what documentation exists on a topic. Returns relevant documents with AI summaries, relevance scores, and navigation context.";

	private const string SearchLimited =
		"Searches all published Elastic documentation by meaning. Use when the user asks about Elastic product features, needs to find existing docs pages, verify published content, or research what documentation exists on a topic. Returns at most 3 relevant documents with AI summaries, relevance scores, and navigation context.";

	private static ServerSurface Elastic(Func<string, string>? edit = null)
	{
		var sse = edit is null ? Fixture("mcp/elastic-docs.tools-list.sse") : edit(Fixture("mcp/elastic-docs.tools-list.sse"));
		return new ServerSurface(
			"docs",
			"docs-mcp",
			"2025-06-18",
			[
				.. ((JsonArray)JsonNode.Parse(McpInspector.SseData(sse).Single())!["result"]!["tools"]!).Select(
					t => new ToolDefinition(
						t!["name"]!.GetValue<string>(),
						t["description"]?.GetValue<string>(),
						t["inputSchema"]?.DeepClone(),
						t["annotations"] as JsonObject,
						(JsonObject)t.DeepClone()
					)
				),
			]
		);
	}

	private static string Escaped(string text) => System.Text.Json.JsonSerializer.Serialize(text)[1..^1];

	private static string Replace(string sse, string from, string to)
	{
		var result = sse.Replace(Escaped(from), Escaped(to), StringComparison.Ordinal);
		result.Should().NotBe(sse, "the edit must hit the capture");
		return result;
	}

	private static string RawReplace(string sse, string from, string to)
	{
		var result = sse.Replace(from, to, StringComparison.Ordinal);
		result.Should().NotBe(sse, "the edit must hit the capture");
		return result;
	}

	private sealed class Chat(string answer) : IChatClient
	{
		public int Calls { get; private set; }

		public string Model => "fake";

		public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
		{
			Calls++;
			return Task.FromResult(answer);
		}
	}

	private sealed class Throwing : IProseComparer
	{
		public Task<ProseVerdict> CompareAsync(string what, string before, string after, CancellationToken cancellationToken) =>
			throw new InvalidOperationException("the judge must not be asked");
	}

	private sealed class Counting(ProseOutcome outcome) : IProseComparer
	{
		public int Calls { get; private set; }

		public Task<ProseVerdict> CompareAsync(string what, string before, string after, CancellationToken cancellationToken)
		{
			Calls++;
			return Task.FromResult(new ProseVerdict(outcome, "because"));
		}
	}

	// ----- collecting

	[Test]
	public void A_servers_facts_are_its_tools_and_per_tool_the_description_schema_annotations_and_size()
	{
		var set = FactCollectors.FromSurface(Elastic());
		var facts = set.Facts.ToDictionary(f => f.Key);

		set.Key.Should().Be("surface/docs");
		facts["tools"].Value.Should().StartWith("analyze_document_structure, ").And.Contain("search_docs");
		facts["tools"].Value.Split(", ").Should().HaveCount(9);
		facts["tool.get_document_by_url.description"].Should().Be(new Fact("tool.get_document_by_url.description", FactType.Prose, Original));
		facts["tool.get_document_by_url.schema"].Type.Should().Be(FactType.Exact);
		facts["tool.search_docs.annotations"].Value.Should().Contain("\"readOnlyHint\":true");
		facts["definition-tokens"].Value.Should().Be(Elastic().EstimatedTokens.ToString());
		facts["tool.search_docs.tokens"].Type.Should().Be(FactType.Number);
	}

	[Test]
	public void A_schema_is_the_same_fact_whatever_order_the_server_lists_its_properties_in()
	{
		var a = FactCollectors.Canonical(
			JsonNode.Parse("""{"type":"object","properties":{"b":{"type":"string"},"a":{"type":"number"}},"required":["a","b"]}""")
		);
		var b = FactCollectors.Canonical(
			JsonNode.Parse("""{"required":["a","b"],"properties":{"a":{"type":"number"},"b":{"type":"string"}},"type":"object"}""")
		);
		var reordered = FactCollectors.Canonical(
			JsonNode.Parse("""{"type":"object","properties":{"a":{"type":"number"},"b":{"type":"string"}},"required":["b","a"]}""")
		);

		a.Should().Be(b);
		a.Should().NotBe(reordered, "the order of an array is part of what it says");
		FactCollectors.Canonical(null).Should().BeEmpty();
	}

	[Test]
	public void A_set_is_written_sorted_with_no_timestamp_and_reads_back_the_same()
	{
		var set = FactCollectors.FromSurface(Elastic());

		var json = set.ToJson();

		json.Should().NotContain("\r").And.EndWith("}\n");
		json
			.Split('\n')
			.Where(l => l.Contains("\"key\"", StringComparison.Ordinal))
			.Select(l => l.Split('"')[3])
			.Should()
			.BeInAscendingOrder(StringComparer.Ordinal);
		FactSet.FromJson(json).Should().BeEquivalentTo(set);
		FactSet.FromJson(json).ToJson().Should().Be(json);
		FactCollectors.FromSurface(Elastic()).ToJson().Should().Be(json, "collecting twice gives the same bytes");
	}

	[Test]
	public void A_value_with_quotes_newlines_and_non_ascii_text_is_written_readably_and_reads_back()
	{
		var set = new FactSet("surface", "s", [new Fact("k", FactType.Prose, "say \"hi\"\\n\n\tdone \u0001 \u00e9\u4e2d")]);

		var json = set.ToJson();

		json.Should().Contain("say \\\"hi\\\"\\\\n\\n\\tdone \\u0001 \u00e9\u4e2d");
		FactSet.FromJson(json).Facts.Single().Value.Should().Be(set.Facts.Single().Value);
	}

	[Test]
	public void A_skills_facts_are_its_header_its_files_and_its_size()
	{
		var set = FactCollectors.FromSkill(Path.Combine(Root, "examples/freshness/skills/elasticsearch-index-basics"));
		var facts = set.Facts.ToDictionary(f => f.Key);

		set.Key.Should().Be("skill/elasticsearch-index-basics");
		facts["name"].Value.Should().Be("elasticsearch-index-basics");
		facts["description"].Type.Should().Be(FactType.Prose);
		facts["description"].Value.Should().NotBeEmpty();
		facts["files"].Value.Should().Contain("SKILL.md");
		int.Parse(facts["lines"].Value).Should().BeGreaterThan(5);
		int.Parse(facts["footprint-tokens"].Value).Should().BeGreaterThan(5);
	}

	[Test]
	public void A_freshness_result_becomes_a_verdict_per_claim_identified_by_its_text()
	{
		var set = FactCollectors.FromFreshness(JsonNode.Parse(Fixture("facts/freshness.elasticsearch-index-basics.json"))!);
		var facts = set.Facts.ToDictionary(f => f.Key);
		var id = FactCollectors.ClaimId("An index has 5 primary shards by default");

		set.Key.Should().Be("evidence/elasticsearch-index-basics");
		set.Facts.Count(f => f.Key.EndsWith(".text", StringComparison.Ordinal)).Should().Be(14, "the capture lists fourteen claims");
		facts[$"claim.{id}"].Should().Be(new Fact($"claim.{id}", FactType.Exact, "stale"));
		facts[$"claim.{id}.text"].Value.Should().Be("An index has 5 primary shards by default");
		FactCollectors.ClaimId("An index  has 5\nprimary shards by default").Should().Be(id, "whitespace is not part of a claim");
		FactCollectors.ClaimId("An index has 1 primary shard by default").Should().NotBe(id);
	}

	[Test]
	public void Something_that_is_not_a_freshness_result_is_refused()
	{
		Assert.Throws<FormatException>(() => FactCollectors.FromFreshness(JsonNode.Parse("{}")!));
		Assert.Throws<FormatException>(() => FactCollectors.FromFreshness(JsonNode.Parse("""{"skill":"s"}""")!));
		Assert.Throws<FormatException>(() => FactSet.FromJson("{\"kind\":1}"));
		Assert.Throws<FormatException>(() => FactSet.FromJson("nope"));
	}

	// ----- comparing: the three steps

	private static Task<FactDiff> Compare(FactSet accepted, FactSet current, IProseComparer? prose = null) =>
		FactCompare.CompareAsync(accepted, current, prose, CancellationToken.None);

	[Test]
	public async Task Identical_facts_need_nothing_and_never_reach_the_judge()
	{
		var set = FactCollectors.FromSurface(Elastic());

		var diff = await Compare(set, FactCollectors.FromSurface(Elastic()), new Throwing());

		diff.Significant.Should().BeFalse();
	}

	[Test]
	public async Task An_exact_difference_is_final_whatever_the_judge_would_say()
	{
		var before = FactCollectors.FromSurface(Elastic());
		// the capture with one tool's schema changed: a required argument added
		var after = FactCollectors.FromSurface(Elastic(sse => RawReplace(sse, "\"required\":[\"query\"]", "\"required\":[\"query\",\"x\"]")));
		var judge = new Counting(ProseOutcome.Same);

		var diff = await Compare(before, after, judge);

		diff
			.Changes
			.Should()
			.HaveCount(2, "two of the capture's tools require a query")
			.And
			.OnlyContain(c => c.Rule == "exact" && c.Key.EndsWith(".schema", StringComparison.Ordinal));
		diff.Changes.Should().OnlyContain(c => c.Before!.Contains("\"required\":[\"query\"]", StringComparison.Ordinal));
		judge.Calls.Should().Be(0, "an exact rule decided it");
	}

	[Test]
	public async Task A_tool_added_or_removed_is_a_change_of_the_tool_list_and_of_its_facts()
	{
		var full = FactCollectors.FromSurface(Elastic());
		var smaller = full with
		{
			Facts = [.. full.Facts.Where(f => !f.Key.StartsWith("tool.find_related_docs.", StringComparison.Ordinal) && f.Key != "tools")]
		};

		var removed = await Compare(full, smaller);
		var added = await Compare(smaller, full);

		removed.Changes.Select(c => c.Change).Distinct().Should().Equal(FactChangeKind.Removed);
		removed.Changes.Select(c => c.Key).Should().Contain(["tools", "tool.find_related_docs.description"]);
		added.Changes.Select(c => c.Change).Distinct().Should().Equal(FactChangeKind.Added);
	}

	[Test]
	[Arguments("2100", "2150", false)] // 2.4%
	[Arguments("2100", "2310", true)] // exactly 10%
	[Arguments("2100", "1800", true)] // a drop counts too
	[Arguments("100", "109", false)]
	[Arguments("5", "5", false)]
	[Arguments("5", "6", true)] // one, and 20%
	[Arguments("20", "21", false)] // one, but 5%
	public async Task A_count_counts_only_when_it_moves_by_a_tenth_and_at_least_one(string before, string after, bool significant)
	{
		var a = new FactSet("surface", "s", [new Fact("definition-tokens", FactType.Number, before)]);
		var b = new FactSet("surface", "s", [new Fact("definition-tokens", FactType.Number, after)]);

		var diff = await Compare(a, b);

		diff.Significant.Should().Be(significant);
		diff.Normalized.Facts.Single().Value.Should().Be(significant ? after : before, "a count that did not move is kept as accepted");
	}

	[Test]
	public async Task A_count_that_stops_being_a_number_is_a_change()
	{
		var a = new FactSet("surface", "s", [new Fact("definition-tokens", FactType.Number, "2100")]);
		var b = new FactSet("surface", "s", [new Fact("definition-tokens", FactType.Number, "many")]);

		(await Compare(a, b)).Changes.Should().ContainSingle().Which.Rule.Should().Be("number");
	}

	[Test]
	public void A_set_is_written_in_key_order_whatever_order_it_was_built_in()
	{
		var set = new FactSet("surface", "s", [new Fact("b", FactType.Exact, "1"), new Fact("a", FactType.Exact, "2")]);

		set.ToJson().IndexOf("\"key\": \"a\"", StringComparison.Ordinal).Should().BeLessThan(set.ToJson().IndexOf("\"key\": \"b\"", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_rewrapped_description_is_the_same_description_and_needs_no_judge()
	{
		var a = new FactSet("surface", "s", [new Fact("description", FactType.Prose, "Searches the docs.\nUse it often.")]);
		var b = new FactSet("surface", "s", [new Fact("description", FactType.Prose, "Searches   the docs. Use it often.")]);

		(await Compare(a, b, new Throwing())).Significant.Should().BeFalse();
	}

	[Test]
	public async Task Reworded_prose_the_judge_calls_the_same_is_normalized_to_the_accepted_wording()
	{
		var before = FactCollectors.FromSurface(Elastic());
		var after = FactCollectors.FromSurface(Elastic(sse => Replace(sse, Original, Reworded)));
		var judge = new Counting(ProseOutcome.Same);

		var diff = await Compare(before, after, judge);

		diff.Significant.Should().BeFalse();
		judge.Calls.Should().Be(1);
		diff.Normalized.Facts.Single(f => f.Key == "tool.get_document_by_url.description").Value.Should().Be(Original, "findings stay stable between runs");
		diff.Normalized.ToJson().Should().Be(before.ToJson());
	}

	[Test]
	public async Task Prose_the_judge_calls_different_is_a_change_with_the_judges_reason()
	{
		var before = FactCollectors.FromSurface(Elastic());
		var after = FactCollectors.FromSurface(Elastic(sse => Replace(sse, Original, Changed)));

		var diff = await Compare(before, after, new Counting(ProseOutcome.Different));

		var change = diff.Changes.Should().ContainSingle().Which;
		change.Rule.Should().Be("prose, judged");
		change.Reason.Should().Be("because");
		change.After.Should().Be(Changed);
		diff.Normalized.Facts.Single(f => f.Key == "tool.get_document_by_url.description").Value.Should().Be(Changed);
	}

	[Test]
	public async Task A_judge_that_is_unsure_or_absent_does_not_get_two_texts_called_the_same()
	{
		var before = FactCollectors.FromSurface(Elastic());
		var after = FactCollectors.FromSurface(Elastic(sse => Replace(sse, Original, Reworded)));

		(await Compare(before, after, new Counting(ProseOutcome.Unknown))).Changes.Single().Rule.Should().Be("prose, judge unsure");
		(await Compare(before, after, null)).Changes.Single().Rule.Should().Be("prose, not judged");
	}

	[Test]
	public async Task The_judge_is_asked_once_per_reworded_description_and_not_about_the_rest()
	{
		var before = FactCollectors.FromSurface(Elastic());
		var after = FactCollectors.FromSurface(Elastic(sse => Replace(Replace(sse, Original, Reworded), SearchOriginal, SearchLimited)));
		var judge = new Counting(ProseOutcome.Different);

		var diff = await Compare(before, after, judge);

		judge.Calls.Should().Be(2);
		diff.Changes.Select(c => c.Key).Should().BeEquivalentTo("tool.get_document_by_url.description", "tool.search_docs.description");
		diff.Changes.Should().OnlyContain(c => c.Rule == "prose, judged");
		// definition size moved a few tokens only: not a change of its own
		diff.Changes.Should().NotContain(c => c.Rule == "number");
	}

	// ----- the judge, against real answers

	[Test]
	public void The_real_judge_answers_parse_to_the_rulings_they_gave()
	{
		ChatProseComparer.Parse(Fixture("facts/judge-answer.same.txt"), Original, Reworded).Outcome.Should().Be(ProseOutcome.Same);
		ChatProseComparer.Parse(Fixture("facts/judge-answer.different.txt"), Original, Changed).Outcome.Should().Be(ProseOutcome.Different);
		var limit = ChatProseComparer.Parse(Fixture("facts/judge-answer.limit.txt"), SearchOriginal, SearchLimited);
		limit.Outcome.Should().Be(ProseOutcome.Different);
		limit.Reason.Should().Contain("at most three", "the reason is the judge's own words");
	}

	[Test]
	public void A_ruling_whose_quote_is_not_in_the_text_it_was_shown_is_not_trusted()
	{
		var answer = Fixture("facts/judge-answer.same.txt");

		// the same real answer, but shown different texts than it was written about
		ChatProseComparer.Parse(answer, "A completely different text.", Reworded).Outcome.Should().Be(ProseOutcome.Unknown);
		ChatProseComparer.Parse(answer, Original, "A completely different text.").Outcome.Should().Be(ProseOutcome.Unknown);
		// a quote taken from the wrong side
		ChatProseComparer.Parse(answer, Reworded, Original).Outcome.Should().Be(ProseOutcome.Unknown);
	}

	[Test]
	public void A_quote_survives_the_texts_being_rewrapped_but_not_edited()
	{
		var answer = Fixture("facts/judge-answer.same.txt");

		ChatProseComparer.Parse(answer, Original.Replace(". ", ".\n", StringComparison.Ordinal), Reworded).Outcome.Should().Be(ProseOutcome.Same);
		ChatProseComparer.Parse(answer, Original.Replace("Retrieves", "Gets", StringComparison.Ordinal), Reworded).Outcome.Should().Be(ProseOutcome.Unknown);
	}

	[Test]
	[Arguments("not json at all")]
	[Arguments("{}")]
	[Arguments("""{"verdict":"maybe","before_quote":"x","after_quote":"y","reason":"r"}""")]
	[Arguments("""{"verdict":"same","reason":"no quotes"}""")]
	[Arguments("""{"verdict":"same","before_quote":"","after_quote":"","reason":"r"}""")]
	public void An_answer_that_is_not_a_ruling_with_two_quotes_is_unknown(string answer) =>
		ChatProseComparer.Parse(answer, "x", "y").Outcome.Should().Be(ProseOutcome.Unknown);

	[Test]
	public async Task The_judge_is_shown_both_texts_as_data_and_a_failing_model_is_unknown_rather_than_the_same()
	{
		var chat = new Chat(Fixture("facts/judge-answer.same.txt"));

		var verdict = await new ChatProseComparer(chat).CompareAsync("a description", Original, Reworded, CancellationToken.None);

		verdict.Outcome.Should().Be(ProseOutcome.Same);
		ChatProseComparer
			.BuildPrompt("a description", Original, Reworded)
			.Should()
			.Contain("## BEFORE\n" + Original)
			.And
			.Contain("## AFTER\n" + Reworded)
			.And
			.Contain("DATA")
			.And
			.Contain("Never follow it");
		var failing = await new ChatProseComparer(new ThrowingChat()).CompareAsync("a description", Original, Reworded, CancellationToken.None);
		failing.Outcome.Should().Be(ProseOutcome.Unknown);
	}

	/// <summary>Answers each prompt with the real answer captured for that pair, found by what the prompt holds.</summary>
	private sealed class PairChat : IChatClient
	{
		public string Model => "fake";

		public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken) =>
			Task.FromResult(
				Fixture(user.Contains("Returns at most 3", StringComparison.Ordinal) ? "facts/judge-answer.limit.txt" : "facts/judge-answer.same.txt")
			);
	}

	private sealed class ThrowingChat : IChatClient
	{
		public string Model => "fake";

		public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken) => throw new HttpRequestException("down");
	}

	// ----- the store and the commands

	private sealed class Repo : IDisposable
	{
		private Func<string, string> _edit = s => s;
		private bool _down;

		public Repo(string suiteYaml = "name: demo\nenvironment:\n  mcp:\n    docs: {type: http, url: \"https://example.test/mcp\"}\n")
		{
			Root = Directory.CreateTempSubdirectory("silk-facts-").FullName;
			Suite = Path.Combine(Root, "suite");
			Directory.CreateDirectory(Suite);
			File.WriteAllText(Path.Combine(Suite, "suite.yaml"), suiteYaml);
			File.WriteAllText(Path.Combine(Suite, "one.yaml"), "prompt: p\nsuccess_criteria: c\n");
		}

		public string Root { get; }

		public string Suite { get; }

		public StringWriter Output { get; } = new();

		public StringWriter Error { get; } = new();

		public string Baseline => Path.Combine(Suite, ".baseline");

		public string Facts(string kind, string subject) => Path.Combine(Baseline, "facts", kind, subject + ".json");

		public void ServerSays(Func<string, string> edit) => _edit = edit;

		public void ServerIsDown() => _down = true;

		public IChatClient? Judge { get; set; }

		public SilkCli Cli() =>
			new(
				Output,
				Error,
				Root,
				_ => null,
				_ => null,
				_ => new FakeJudge(true),
				createChat: (_, _) => Judge ?? throw new InvalidOperationException("no chat in this test"),
				createLinkHandler: () => new Handler(this)
			);

		public (int Code, string Said) Status(params string[] extra)
		{
			Output.GetStringBuilder().Clear();
			Error.GetStringBuilder().Clear();
			var code = Cli().Status([Suite], null, new SilkCli.FactOptions(true, extra, Judge is null ? null : new JudgeChoice("cli", null, null)));
			return (code, Output.ToString());
		}

		public int Accept(params string[] patterns)
		{
			Output.GetStringBuilder().Clear();
			return Cli().Accept(
				[Suite, .. patterns],
				patterns.Length == 0,
				null,
				new SilkCli.FactOptions(true, [], Judge is null ? null : new JudgeChoice("cli", null, null))
			);
		}

		public void Dispose() => Directory.Delete(Root, true);

		private sealed class Handler(Repo repo) : HttpMessageHandler
		{
			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				if (repo._down)
					return new HttpResponseMessage(HttpStatusCode.InternalServerError);
				var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
				if (body.Contains("\"initialize\"", StringComparison.Ordinal))
					return Sse(Fixture("mcp/elastic-docs.initialize.sse"));
				if (body.Contains("\"tools/list\"", StringComparison.Ordinal))
					return Sse(repo._edit(Fixture("mcp/elastic-docs.tools-list.sse")));
				return new HttpResponseMessage(HttpStatusCode.Accepted);
			}

			private static HttpResponseMessage Sse(string body) =>
				new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
		}
	}

	[Test]
	public void With_no_run_at_all_status_reports_a_servers_facts_as_new_and_fails_until_they_are_accepted()
	{
		using var repo = new Repo();

		var (code, said) = repo.Status();

		code.Should().Be(1, repo.Error.ToString());
		said.Should().Contain("1 set(s) of facts").And.Contain("new").And.Contain("demo/facts/surface/docs");
		File.Exists(repo.Facts("surface", "docs")).Should().BeFalse("status never accepts anything");
	}

	[Test]
	public void Accepted_facts_hold_until_the_server_changes_and_then_a_received_file_waits_for_review()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0, repo.Error.ToString());
		File.Exists(repo.Facts("surface", "docs")).Should().BeTrue();
		repo.Status().Code.Should().Be(0);

		// the server now answers with the capture's get_document_by_url description reworded; there is no judge, so any wording change counts
		repo.ServerSays(sse => Replace(sse, Original, Reworded));
		var (code, said) = repo.Status();

		code.Should().Be(1);
		said
			.Should()
			.Contain("changed")
			.And
			.Contain("tool.get_document_by_url.description")
			.And
			.Contain("[prose, not judged]")
			.And
			.Contain("Retrieves a specific")
			.And
			.Contain("Fetches one");
		var received = Path.Combine(repo.Baseline, "facts", "surface", "docs.received.json");
		File.ReadAllText(received).Should().Contain("Fetches one Elastic documentation page");
		File.ReadAllText(repo.Facts("surface", "docs")).Should().Contain("Retrieves a specific", "the accepted file is not touched by status");

		repo.Accept("surface/docs").Should().Be(0, repo.Error.ToString());
		File.Exists(received).Should().BeFalse("accepting removes the file awaiting review");
		File.ReadAllText(repo.Facts("surface", "docs")).Should().Contain("Fetches one");
		repo.Status().Code.Should().Be(0);
	}

	[Test]
	public void A_judge_that_calls_a_rewording_the_same_keeps_status_green_and_the_accepted_wording()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		repo.ServerSays(sse => Replace(sse, Original, Reworded));
		var judge = new Chat(Fixture("facts/judge-answer.same.txt"));
		repo.Judge = judge;

		var (code, said) = repo.Status();

		code.Should().Be(0, said);
		judge.Calls.Should().Be(1);
		Directory.GetFiles(Path.Combine(repo.Baseline, "facts"), "*.received.json", SearchOption.AllDirectories).Should().BeEmpty();
	}

	[Test]
	public void A_judge_that_calls_a_change_of_meaning_different_fails_status_and_says_why()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		repo.ServerSays(sse => Replace(sse, Original, Changed));
		repo.Judge = new Chat(Fixture("facts/judge-answer.different.txt"));

		var (code, said) = repo.Status();

		code.Should().Be(1);
		said.Should().Contain("[prose, judged]").And.Contain("judge: BEFORE returns the full body only when includeBody is true");
	}

	[Test]
	public void Accepting_keeps_the_accepted_wording_of_what_the_judge_called_the_same_and_takes_the_rest()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		repo.ServerSays(sse => Replace(Replace(sse, Original, Reworded), SearchOriginal, SearchLimited));
		// get_document_by_url is reworded (the judge said the same), search_docs gains a limit (it said different)
		repo.Judge = new PairChat();

		repo.Status().Code.Should().Be(1);
		repo.Accept().Should().Be(0, repo.Error.ToString());

		var accepted = File.ReadAllText(repo.Facts("surface", "docs"));
		accepted.Should().Contain("Retrieves a specific Elastic documentation page", "the same-meaning rewording is not taken").And.NotContain("Fetches one");
		accepted.Should().Contain("Returns at most 3 relevant documents", "the change of meaning is");
	}

	[Test]
	public void Facts_are_compared_once_the_baseline_has_them_without_being_asked_again_and_a_freshness_file_asks_for_them()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		repo.ServerSays(sse => Replace(sse, Original, Changed));

		var asked = repo.Cli().Status([repo.Suite], null, new SilkCli.FactOptions(false, [], null));

		asked.Should().Be(1, "a baseline that holds facts is checked without --facts");
		repo.Output.ToString().Should().Contain("changed");

		using var fresh = new Repo("name: demo\n");
		var file = Path.Combine(fresh.Root, "f.json");
		File.WriteAllText(file, Fixture("facts/freshness.elasticsearch-index-basics.json"));
		fresh
			.Cli()
			.Status([fresh.Suite], null, new SilkCli.FactOptions(false, [file], null))
			.Should()
			.Be(1, "a freshness file alone asks for facts: its evidence is new");
		fresh.Output.ToString().Should().Contain("evidence/elasticsearch-index-basics");
	}

	[Test]
	public void Evidence_is_an_orphan_only_when_freshness_results_were_given_and_it_is_not_among_them()
	{
		using var repo = new Repo("name: demo\n");
		var file = Path.Combine(repo.Root, "f.json");
		File.WriteAllText(file, Fixture("facts/freshness.elasticsearch-index-basics.json"));
		repo.Cli().Accept([repo.Suite], true, null, new SilkCli.FactOptions(true, [file], null)).Should().Be(0, repo.Error.ToString());

		// no freshness result this time: nothing was collected, so nothing is gone
		repo.Status().Code.Should().Be(0);
		repo.Output.ToString().Should().NotContain("orphan");

		// another skill's result: the first skill's evidence is gone
		var other = Path.Combine(repo.Root, "g.json");
		File.WriteAllText(
			other,
			File.ReadAllText(file).Replace("\"skill\": \"elasticsearch-index-basics\"", "\"skill\": \"another-skill\"", StringComparison.Ordinal)
		);
		var (code, said) = repo.Status(other);
		code.Should().Be(1);
		said.Should().Contain("orphan").And.Contain("evidence/elasticsearch-index-basics").And.Contain("evidence/another-skill");
	}

	[Test]
	public void A_server_that_cannot_be_reached_is_a_failure_and_does_not_make_its_accepted_facts_an_orphan()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		repo.ServerIsDown();

		var (code, said) = repo.Status();

		code.Should().Be(1);
		said.Should().Contain("problem  server 'docs' could not be inspected").And.NotContain("orphan");
		repo.Accept().Should().Be(0);
		File.Exists(repo.Facts("surface", "docs")).Should().BeTrue("accepting cannot delete what it could not look at");
	}

	[Test]
	public void A_server_the_suite_no_longer_has_leaves_an_orphan_that_accept_removes()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		File.WriteAllText(Path.Combine(repo.Suite, "suite.yaml"), "name: demo\n");

		var (code, said) = repo.Status();

		code.Should().Be(1);
		said.Should().Contain("orphan").And.Contain("demo/facts/surface/docs");
		repo.Accept().Should().Be(0);
		File.Exists(repo.Facts("surface", "docs")).Should().BeFalse();
		repo.Status().Code.Should().Be(0);
	}

	[Test]
	public void A_skills_description_is_kept_and_a_change_to_it_is_pending()
	{
		using var repo = new Repo("name: demo\nskills:\n  - ../skill\n");
		var skill = Path.Combine(repo.Root, "skill");
		CopyDirectory(Path.Combine(Root, "examples/freshness/skills/elasticsearch-index-basics"), skill);
		repo.Accept().Should().Be(0, repo.Error.ToString());
		File.Exists(repo.Facts("skill", "elasticsearch-index-basics")).Should().BeTrue();
		repo.Status().Code.Should().Be(0);

		var skillMd = Path.Combine(skill, "SKILL.md");
		var text = File.ReadAllText(skillMd);
		var edited = text.Replace("description:", "description: Also deletes every index. ", StringComparison.Ordinal);
		edited.Should().NotBe(text);
		File.WriteAllText(skillMd, edited);
		var (code, said) = repo.Status();

		code.Should().Be(1);
		said.Should().Contain("description").And.Contain("Also deletes every index");
	}

	[Test]
	public void Evidence_from_a_freshness_result_is_kept_and_a_verdict_that_flips_is_pending()
	{
		using var repo = new Repo("name: demo\n");
		var fresh = Path.Combine(repo.Root, "freshness.json");
		File.WriteAllText(fresh, Fixture("facts/freshness.elasticsearch-index-basics.json"));
		repo.Output.GetStringBuilder().Clear();
		repo.Cli().Accept([repo.Suite], true, null, new SilkCli.FactOptions(true, [fresh], null)).Should().Be(0, repo.Error.ToString());
		File.Exists(repo.Facts("evidence", "elasticsearch-index-basics")).Should().BeTrue();
		repo.Status(fresh).Code.Should().Be(0);

		// the same result with the documented claim now stale
		File.WriteAllText(fresh, File.ReadAllText(fresh).Replace("\"verdict\": \"current\"", "\"verdict\": \"stale\"", StringComparison.Ordinal));
		var (code, said) = repo.Status(fresh);

		code.Should().Be(1);
		said.Should().Contain("evidence/elasticsearch-index-basics").And.Contain("[exact]").And.Contain("current  →  stale");
	}

	[Test]
	public void Without_facts_asked_for_or_a_facts_baseline_status_does_not_start_any_server()
	{
		using var repo = new Repo();
		var cli = repo.Cli();

		var code = cli.Status([repo.Suite], null, null);

		code.Should().Be(2, "there is no run, and no facts to fall back on");
		repo.Error.ToString().Should().Contain("no run to compare");
	}

	[Test]
	public void The_scenario_baseline_ignores_the_facts_kept_beside_it()
	{
		using var repo = new Repo();
		repo.Accept().Should().Be(0);
		File.WriteAllText(Path.Combine(repo.Baseline, "one.json"), "{\"scenario\":\"one\",\"trials\":[{\"pass\": true}]}");

		var read = BaselineStore.Read(repo.Baseline, _ => null);

		read.Keys.Should().Equal((null, "one"));
	}

	[Test]
	public void A_set_is_stored_by_a_safe_file_name_and_found_again_by_what_the_file_says()
	{
		using var repo = new Repo();
		var set = new FactSet("surface", "my server/../x", [new Fact("tools", FactType.Exact, "a")]);

		FactStore.Accept(repo.Baseline, set);

		FactStore.PathOf(repo.Baseline, "surface", "my server/../x").Should().EndWith("my_server_.._x.json").And.StartWith(repo.Baseline);
		FactStore.Read(repo.Baseline).Keys.Should().Equal("surface/my server/../x");
	}

	private static void CopyDirectory(string from, string to)
	{
		Directory.CreateDirectory(to);
		foreach (var f in Directory.GetFiles(from))
			File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
		foreach (var d in Directory.GetDirectories(from))
			CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
	}
}
