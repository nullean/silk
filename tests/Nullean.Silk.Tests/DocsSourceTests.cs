using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Freshness;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>
/// Documentation sources that are not MCP servers (<c>silk freshness --docs-source</c>). The OpenAPI document is the Swagger Petstore's, served as
/// published; the search response is MDN's; the two transcripts are real <c>silk freshness</c> runs on Claude (haiku) against them, reduced to
/// the documentation tool calls and the answer (Fixtures/README.md).
/// </summary>
public class DocsSourceTests
{
	private static OpenApiSource Petstore() => (OpenApiSource)DocsSource.Parse(Fixture("docs/petstore.openapi.json"));

	// ---- reading a source file

	[Test]
	public void An_openapi_document_and_a_search_endpoint_are_told_apart_by_their_keys()
	{
		Petstore().Name.Should().Be("Swagger Petstore - OpenAPI 3.0");
		Petstore()
			.Operations
			.Should()
			.HaveCountGreaterThan(15)
			.And
			.Contain(o => o.Id == "findPetsByStatus" && o.Method == "get" && o.Path == "/pet/findByStatus");
		var search = (SearchSource)DocsSource.Parse(Fixture("docs/mdn.source.json"));
		search.Name.Should().Be("MDN Web Docs");
		search.UrlFor("abort controller").AbsoluteUri.Should().Be("https://developer.mozilla.org/api/v1/search?q=abort%20controller&locale=en-US&size=5");
	}

	[Test]
	public void A_swagger_2_document_is_an_openapi_source_too()
	{
		DocsSource
			.Parse("""{"swagger":"2.0","info":{"title":"Old"},"paths":{"/a":{"get":{"summary":"Gets a"}}}}""")
			.Should()
			.BeOfType<OpenApiSource>()
			.Which
			.Name
			.Should()
			.Be("Old");
	}

	[Test]
	public void A_query_is_escaped_whole_so_a_separator_in_it_cannot_add_a_parameter()
	{
		var search = (SearchSource)DocsSource.Parse(Fixture("docs/mdn.source.json"));

		search.UrlFor("a&b=c#d").AbsoluteUri.Should().Contain("q=a%26b%3Dc%23d&locale=en-US");
	}

	[Test]
	public void A_source_that_is_neither_or_is_malformed_is_refused_with_what_it_needs()
	{
		string Message(string text) => ((Action)(() => DocsSource.Parse(text))).Should().Throw<FormatException>().Which.Message;

		Message("openapi: 3.0.0\npaths: {}").Should().Contain("convert a YAML one first");
		Message("[]").Should().Contain("not a JSON object");
		Message("""{"info":{}}""").Should().Contain("neither an OpenAPI document").And.Contain("search_url");
		Message("""{"openapi":"3.0.0"}""").Should().Contain("no paths");
		Message("""{"search_url":"https://x.test/s"}""").Should().Contain("{query}");
		Message("""{"search_url":"ftp://x.test/s?q={query}"}""").Should().Contain("http or https");
		Message("""{"search_url":"https://x.test/s?q={query}","headers":{"A":1}}""").Should().Contain("must be a string");
		Message("""{"search_url":"https://x.test/s?q={query}","max_chars":10}""").Should().Contain("at least 1000");
	}

	// ---- an OpenAPI document

	[Test]
	public void Searching_finds_the_operations_whose_words_all_appear_best_first_and_says_when_none_does()
	{
		var api = Petstore();

		api.Search("pet status").Should().StartWith("GET /pet/findByStatus (findPetsByStatus): Finds Pets by status.");
		api.Search("findByTags").Should().Contain("GET /pet/findByTags");
		api.Search("order").Split('\n').Should().HaveCountLessThanOrEqualTo(10);
		api.Search("e").Split('\n').Should().HaveCount(10, "more operations match than are returned, and ten are");
		var pets = api.Search("pet").Split('\n');
		pets.Take(8).Should().OnlyContain(l => l.Contains(" /pet", StringComparison.Ordinal), "a word in the path outranks one only in the text");
		pets[8].Should().Contain("/store/inventory");
		api.Search("zebra crossing").Should().Be("no operation of Swagger Petstore - OpenAPI 3.0 matches 'zebra crossing'.");
		api.Search("  ").Should().Contain("give some words");
		api.Search("pet zebra").Should().Contain("no operation", "every word must appear, not any of them");
	}

	[Test]
	public void Describing_an_operation_gives_the_documents_own_words_for_its_description_parameters_and_responses()
	{
		var api = Petstore();

		var byId = api.Describe("getOrderById")!;
		byId.Should().Contain("GET /store/order/{orderId}").And.Contain("operationId: getOrderById");
		byId.Should().Contain("description: For valid response try integer IDs with value <= 5 or > 10. Other values will generate exceptions.");
		byId.Should().Contain("parameter orderId (in path, required): ID of order that needs to be fetched [type integer, format int64]");
		byId.Should().Contain("response 400: Invalid ID supplied");
		api.Describe("get /store/order/{orderId}").Should().Be(byId, "a method and path name it too, whatever the case of the method");
		api.Describe("nope").Should().BeNull();
	}

	[Test]
	public void An_enum_default_and_a_request_body_are_described_and_references_are_followed()
	{
		var api = Petstore();

		api.Describe("findPetsByStatus")!
			.Should()
			.Contain("parameter status (in query, required)")
			.And
			.Contain("one of available, pending, sold")
			.And
			.Contain("default \"available\"");
		var add = api.Describe("POST /pet")!;
		add.Should().Contain("request body: Create a new pet in the store").And.Contain("application/json").And.Contain("properties ").And.Contain("name");
		add.Should().Contain("response 200: Successful operation");
	}

	// ---- the quote rule is unchanged

	private static IReadOnlyList<FreshnessFinding> Check(string transcriptFixture, string server = "docs-source")
	{
		var t = TranscriptJson.FromJson(JsonNode.Parse(Fixture("docs/" + transcriptFixture)));
		return FreshnessCheck.Evaluate(t.FinalAnswer!, t.ToolCalls, server);
	}

	[Test]
	public void A_real_openapi_run_keeps_the_verdicts_whose_quote_the_document_returned_and_downgrades_the_one_whose_quote_it_did_not()
	{
		var findings = Check("freshness-openapi.transcript.json");

		findings
			.Select(f => f.Verdict)
			.OrderBy(v => v)
			.Should()
			.Equal(FreshnessVerdict.Current, FreshnessVerdict.Current, FreshnessVerdict.Stale, FreshnessVerdict.Unverifiable);
		var stale = findings.Single(f => f.Verdict == FreshnessVerdict.Stale);
		stale.Claim.Should().Contain("Order ids must be 1 to 5");
		stale.Quote.Should().Contain("<= 5 or > 10");
		findings.Single(f => f.Verdict == FreshnessVerdict.Unverifiable).Note.Should().Contain("quote does not appear");
	}

	[Test]
	public void The_same_run_counts_for_nothing_when_the_server_is_not_the_docs_source()
	{
		Check("freshness-openapi.transcript.json", "elastic-docs").Should().OnlyContain(f => f.Verdict == FreshnessVerdict.Unverifiable);
	}

	[Test]
	public void A_real_search_run_does_not_believe_a_verdict_the_search_snippets_cannot_back()
	{
		var findings = Check("freshness-search.transcript.json");

		findings.Should().Contain(f => f.Verdict == FreshnessVerdict.Current && f.Quote!.Contains("AbortController.abort()", StringComparison.Ordinal));
		findings.Should().Contain(f => f.Claim.Contains("takes no argument", StringComparison.Ordinal) && f.Verdict == FreshnessVerdict.Unverifiable);
	}
}

public class DocsMcpServerTests
{
	private sealed class Respond(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
	{
		public List<HttpRequestMessage> Seen { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Seen.Add(request);
			return Task.FromResult(answer(request));
		}
	}

	private static Task<JsonObject> Call(
		string tool,
		string arguments,
		DocsSource source,
		HttpMessageHandler? handler = null,
		Func<string, string?>? env = null
	) =>
		Ask(
			"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}}",
			source,
			handler,
			env
		);

	private static async Task<JsonObject> Ask(string line, DocsSource source, HttpMessageHandler? handler = null, Func<string, string?>? env = null)
	{
		using var http = new HttpClient(handler ?? new Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
		return (await DocsMcpServer.HandleAsync(line, source, http, env ?? (_ => null), CancellationToken.None))!;
	}

	private static string Text(JsonObject response) => response["result"]!["content"]![0]!["text"]!.GetValue<string>();

	private static bool IsError(JsonObject response) => response["result"]!["isError"]!.GetValue<bool>();

	private static DocsSource Petstore => DocsSource.Parse(Fixture("docs/petstore.openapi.json"));

	private static SearchSource Mdn => (SearchSource)DocsSource.Parse(Fixture("docs/mdn.source.json"));

	[Test]
	public async Task An_openapi_source_offers_two_tools_and_a_search_endpoint_one()
	{
		string[] Names(JsonObject r) => [.. r["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];

		const string List = """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""";

		Names(await Ask(List, Petstore)).Should().Equal("search_operations", "get_operation");
		Names(await Ask(List, Mdn)).Should().Equal("search_docs");
		(await Ask(List, Petstore))["result"]!["tools"]![0]!["annotations"]!["readOnlyHint"]!.GetValue<bool>().Should().BeTrue();
	}

	[Test]
	public async Task The_openapi_tools_return_the_documents_text_and_say_when_there_is_no_such_operation()
	{
		var found = await Call("get_operation", """{"operation":"getOrderById"}""", Petstore);
		var search = await Call("search_operations", """{"query":"pet status"}""", Petstore);
		var missing = await Call("get_operation", """{"operation":"nope"}""", Petstore);

		IsError(found).Should().BeFalse();
		Text(found).Should().Contain("Other values will generate exceptions.");
		Text(search).Should().Contain("findPetsByStatus");
		IsError(missing).Should().BeTrue();
		Text(missing).Should().Contain("use search_operations");
		IsError(await Call("search_docs", """{"query":"x"}""", Petstore)).Should().BeTrue("a tool of the other kind of source is unknown here");
	}

	[Test]
	public async Task A_search_without_words_is_an_error_and_sends_no_request()
	{
		var handler = new Respond(_ => new HttpResponseMessage(HttpStatusCode.OK));

		var response = await Call("search_docs", """{"query":""}""", Mdn, handler);

		IsError(response).Should().BeTrue();
		Text(response).Should().Contain("give some words");
		handler.Seen.Should().BeEmpty();
	}

	[Test]
	public async Task A_request_that_cannot_be_made_is_an_error_that_says_why()
	{
		var handler = new Respond(_ => throw new HttpRequestException("no route"));

		var response = await Call("search_docs", """{"query":"x"}""", Mdn, handler);

		IsError(response).Should().BeTrue();
		Text(response).Should().Contain("the search failed: no route");
	}

	[Test]
	public async Task The_search_tool_returns_the_endpoints_body_for_the_escaped_query()
	{
		var handler = new Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("docs/mdn-search.response.json")) });

		var response = await Call("search_docs", """{"query":"fetch abort"}""", Mdn, handler);

		IsError(response).Should().BeFalse();
		handler.Seen.Single().RequestUri!.AbsoluteUri.Should().Be("https://developer.mozilla.org/api/v1/search?q=fetch%20abort&locale=en-US&size=5");
		Text(response).Should().Contain("The abort() method of the BackgroundFetchRegistration interface aborts an active background fetch.");
	}

	[Test]
	public async Task A_long_response_is_cut_and_says_how_much_and_a_failed_one_is_an_error_not_evidence()
	{
		var source = new SearchSource("s", "https://x.test/s?q={query}", new Dictionary<string, string>(), 1000);
		var long_ = new Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('a', 1500)) });

		var cut = Text(await Call("search_docs", """{"query":"q"}""", source, long_));
		cut.Should().StartWith(new string('a', 1000)).And.EndWith("[cut: 500 more characters]");

		var refused = await Call("search_docs", """{"query":"q"}""", source, new Respond(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)));
		IsError(refused).Should().BeTrue();
		Text(refused).Should().Contain("429");
		var empty = await Call("search_docs", """{"query":""}""", source);
		IsError(empty).Should().BeTrue();
		IsError(await Call("search_docs", """{"query":"q"}""", source, new Respond(_ => throw new HttpRequestException("no route")))).Should().BeTrue();
	}

	[Test]
	public async Task A_header_is_sent_with_its_environment_reference_resolved_and_a_missing_variable_is_an_error_that_does_not_name_a_value()
	{
		var source = new SearchSource("s", "https://x.test/s?q={query}", new Dictionary<string, string> { ["Authorization"] = "Bearer env:DOCS_TOKEN" }, 5000);
		var handler = new Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });

		await Call("search_docs", """{"query":"q"}""", source, handler, n => n == "DOCS_TOKEN" ? "tok-123" : null);
		handler.Seen.Single().Headers.GetValues("Authorization").Single().Should().Be("Bearer tok-123");

		var unset = await Call("search_docs", """{"query":"q"}""", source, handler);
		IsError(unset).Should().BeTrue();
		Text(unset).Should().Contain("DOCS_TOKEN is not set").And.NotContain("tok-123");
	}

	[Test]
	public async Task A_refused_or_failed_request_never_shows_the_header_value_that_was_sent()
	{
		var source = new SearchSource("s", "https://x.test/s?q={query}", new Dictionary<string, string> { ["Authorization"] = "Bearer env:DOCS_TOKEN" }, 5000);

		string? Env(string n) => n == "DOCS_TOKEN" ? "tok-123" : null;

		var refused = await Call("search_docs", """{"query":"q"}""", source, new Respond(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)), Env);
		var broken = await Call("search_docs", """{"query":"q"}""", source, new Respond(_ => throw new HttpRequestException("no route")), Env);

		IsError(refused).Should().BeTrue();
		IsError(broken).Should().BeTrue();
		Text(refused).Should().Contain("401").And.NotContain("tok-123");
		Text(broken).Should().NotContain("tok-123");
	}

	[Test]
	public async Task The_protocol_basics_answer_and_a_notification_does_not()
	{
		(await Ask("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""", Petstore))["result"]!["protocolVersion"]!
			.GetValue<string>()
			.Should()
			.Be("2024-11-05");
		(await Ask("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", Petstore) is null).Should().BeTrue();
		(await Ask("""{"jsonrpc":"2.0","id":3,"method":"nope"}""", Petstore))["error"]!["code"]!.GetValue<int>().Should().Be(-32601);
		(await Ask("not json", Petstore))["error"]!["code"]!.GetValue<int>().Should().Be(-32700);
	}
}

public class DocsSourceCommandTests
{
	private sealed class Env : IDisposable
	{
		private readonly TempDir _dir = new();

		public Env()
		{
			Skill = Path.Combine(_dir.Path, "petstore-basics");
			Directory.CreateDirectory(Skill);
			File.WriteAllText(
				Path.Combine(Skill, "SKILL.md"),
				"---\nname: petstore-basics\ndescription: x\n---\n\n- Call GET /pet/findByStatus with status.\n"
			);
		}

		public string Skill { get; }

		public string Dir => _dir.Path;

		public StringWriter Error { get; } = new();

		public TrialSpec? Spec { get; private set; }

		public string WriteSource(string name, string text)
		{
			var path = Path.Combine(_dir.Path, name);
			File.WriteAllText(path, text);
			return path;
		}

		public async Task<int> Run(string? source)
		{
			var agent = new FakeAgent(spec =>
			{
				Spec = spec;
				return new Transcript("raw", [], "```json\n{\"findings\":[]}\n```", false, null, null, null);
			});
			var cli = new SilkCli(
				new StringWriter(),
				Error,
				_dir.Path,
				_ => null,
				_ => agent,
				_ => new FakeJudge(true),
				createLinkHandler: () => new Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound))
			);
			return await cli.FreshnessAsync(
				[Skill],
				"fake",
				"https://docs.test/_mcp/",
				Path.Combine(_dir.Path, "out"),
				10,
				60,
				null,
				CancellationToken.None,
				checkLinks: "none",
				docsSourceFile: source
			);
		}

		public void Dispose() => _dir.Dispose();
	}

	private sealed class Respond(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(answer(request));
	}

	[Test]
	public async Task A_docs_source_is_served_by_silk_itself_as_a_stdio_server_and_the_prompt_names_it()
	{
		using var env = new Env();
		var source = env.WriteSource("petstore.json", Fixture("docs/petstore.openapi.json"));

		(await env.Run(source)).Should().Be(0);

		var server = env.Spec!.McpServers.Should().ContainSingle().Which;
		server.Name.Should().Be("docs-source");
		server.Type.Should().Be("stdio");
		server.Args.Should().Equal("docs-mcp", source);
		env
			.Spec
			.Prompt
			.Should()
			.Contain("`docs-source` MCP server")
			.And
			.Contain("Swagger Petstore - OpenAPI 3.0")
			.And
			.Contain("search the operations of its API")
			.And
			.NotContain("elastic-docs")
			.And
			.NotContain("Elastic");
	}

	[Test]
	public async Task A_relative_source_path_is_made_absolute_because_the_server_runs_elsewhere_and_cited_elastic_pages_are_not_read_first()
	{
		using var env = new Env();
		env.WriteSource("petstore.json", Fixture("docs/petstore.openapi.json"));
		File.AppendAllText(Path.Combine(env.Skill, "SKILL.md"), "\nSee https://www.elastic.co/docs/api/doc/elasticsearch.\n");

		(await env.Run("petstore.json")).Should().Be(0);

		env.Spec!.McpServers.Single().Args.Should().Equal("docs-mcp", Path.Combine(env.Dir, "petstore.json"));
		env.Spec.Prompt.Should().NotContain("get_document_by_url").And.NotContain("elastic.co");
	}

	[Test]
	public async Task Without_a_docs_source_the_run_is_what_it_was()
	{
		using var env = new Env();

		(await env.Run(null)).Should().Be(0);

		var server = env.Spec!.McpServers.Should().ContainSingle().Which;
		server.Name.Should().Be("elastic-docs");
		server.Type.Should().Be("http");
		env
			.Spec
			.Prompt
			.Should()
			.Contain("the current Elastic documentation")
			.And
			.Contain("`elastic-docs` MCP server")
			.And
			.Contain("Elastic product behavior")
			.And
			.Contain("search the docs, read pages, look up REST API operations");
	}

	[Test]
	public async Task A_docs_source_that_cannot_be_read_is_a_usage_error_before_any_agent_runs()
	{
		using var env = new Env();

		(await env.Run(Path.Combine(env.Dir, "missing.json"))).Should().Be(2);
		(await env.Run(env.WriteSource("bad.json", """{"info":{}}"""))).Should().Be(2);

		env.Error.ToString().Should().Contain("--docs-source").And.Contain("neither an OpenAPI document");
		env.Spec.Should().BeNull();
	}

	[Test]
	public async Task The_docs_mcp_command_serves_the_source_it_is_given_and_refuses_one_it_cannot_read()
	{
		using var env = new Env();
		var source = env.WriteSource("petstore.json", Fixture("docs/petstore.openapi.json"));
		var output = new StringWriter();
		var errors = new StringWriter();
		var cli = new SilkCli(new StringWriter(), errors, env.Dir, _ => null, _ => null, _ => new FakeJudge(true));

		var code = await cli.DocsMcpAsync(
			source,
			new StringReader("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"search_operations","arguments":{"query":"order"}}}""" + "\n"),
			output,
			CancellationToken.None
		);

		code.Should().Be(0);
		output.ToString().Should().Contain("getOrderById");
		(await cli.DocsMcpAsync(Path.Combine(env.Dir, "missing.json"), new StringReader(""), output, CancellationToken.None)).Should().Be(2);
		errors.ToString().Should().Contain("missing.json");
	}
}
