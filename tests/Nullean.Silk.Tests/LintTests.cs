using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Judging;
using Nullean.Silk.Linting;
using Nullean.Silk.Model;

namespace Nullean.Silk.Tests;

/// <summary>
/// silk lint. The servers are the captures in Fixtures/mcp (Elastic's public documentation server over HTTP, silk's own demo server over
/// stdio) and the skill is the repository's own examples/freshness skill; every broken case is a named change to one of those, made in the test.
/// </summary>
public class LintTests
{
	private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));

	private static string Skill => Path.Combine(Root, "examples", "freshness", "skills", "elasticsearch-index-basics");

	private sealed class Temp : IDisposable
	{
		public Temp() => Directory = System.IO.Directory.CreateTempSubdirectory("silk-lint-");

		public DirectoryInfo Directory { get; }

		public string Path(string name) => System.IO.Path.Combine(Directory.FullName, name);

		/// <summary>A copy of the real skill, which the test then changes.</summary>
		public string CopySkill(string name = "elasticsearch-index-basics")
		{
			var target = Path(name);
			Copy(Skill, target);
			return target;
		}

		public void Dispose() => Directory.Delete(true);

		private static void Copy(string from, string to)
		{
			System.IO.Directory.CreateDirectory(to);
			foreach (var f in System.IO.Directory.GetFiles(from))
				File.Copy(f, System.IO.Path.Combine(to, System.IO.Path.GetFileName(f)));
			foreach (var d in System.IO.Directory.GetDirectories(from))
				Copy(d, System.IO.Path.Combine(to, System.IO.Path.GetFileName(d)));
		}
	}

	private static void Edit(string folder, Func<string, string> change)
	{
		var file = Path.Combine(folder, "SKILL.md");
		var before = File.ReadAllText(file);
		var after = change(before);
		after.Should().NotBe(before, "the change must change the skill, or the test checks nothing");
		File.WriteAllText(file, after);
	}

	private static string[] Rules(LintSubject s) => [.. s.Findings.Select(f => f.Rule)];

	// ----- the skill rules

	[Test]
	public void The_real_example_skill_has_no_finding_and_a_size()
	{
		var result = SkillLint.Check(Skill);

		result.Findings.Should().BeEmpty();
		result.EstimatedTokens.Should().BeGreaterThan(0);
	}

	[Test]
	public void A_folder_with_no_SKILL_md_is_an_error()
	{
		using var t = new Temp();
		Directory.CreateDirectory(t.Path("empty"));

		Rules(SkillLint.Check(t.Path("empty"))).Should().Equal("skill/missing-skill-md");
	}

	[Test]
	public void A_skill_with_no_frontmatter_is_an_error()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(folder, s => s[s.IndexOf("# Elasticsearch", StringComparison.Ordinal)..]);

		Rules(SkillLint.Check(folder)).Should().Contain("skill/frontmatter-missing");
	}

	[Test]
	public void A_frontmatter_that_is_never_closed_is_an_error()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(folder, s => s.Replace("---\n# Elasticsearch", "# Elasticsearch", StringComparison.Ordinal));

		Rules(SkillLint.Check(folder)).Should().Contain("skill/frontmatter-missing");
	}

	[Test]
	public void A_name_with_capitals_is_invalid_and_is_reported_on_its_own_line()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(folder, s => s.Replace("name: elasticsearch-index-basics", "name: Elasticsearch-Index-Basics", StringComparison.Ordinal));

		var finding = SkillLint.Check(folder).Findings.Single(f => f.Rule == "skill/name-invalid");

		finding.Line.Should().Be(2);
		finding.File.Should().EndWith("/SKILL.md");
		finding.Severity.Should().Be(LintSeverity.Error);
	}

	[Test]
	[Arguments("-leading")]
	[Arguments("trailing-")]
	[Arguments("double--hyphen")]
	[Arguments("under_score")]
	[Arguments("claude-helper")]
	[Arguments("has<b>tag</b>")]
	public void Names_the_specification_forbids_are_errors(string name)
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(folder, s => s.Replace("name: elasticsearch-index-basics", "name: " + name, StringComparison.Ordinal));

		Rules(SkillLint.Check(folder)).Should().Contain("skill/name-invalid", name);
	}

	[Test]
	public void A_name_longer_than_64_characters_is_an_error()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		var long65 = new string('a', 65);
		Edit(folder, s => s.Replace("name: elasticsearch-index-basics", "name: " + long65, StringComparison.Ordinal));

		Rules(SkillLint.Check(folder)).Should().Contain("skill/name-invalid");
	}

	[Test]
	public void A_name_that_differs_from_the_folder_is_an_error()
	{
		using var t = new Temp();
		var folder = t.CopySkill("another-folder");

		Rules(SkillLint.Check(folder)).Should().Equal("skill/name-mismatch");
	}

	[Test]
	public void A_missing_or_empty_name_and_description_are_errors()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nlicense: MIT\n---\nbody\n");

		Rules(SkillLint.Check(folder)).Should().BeEquivalentTo("skill/name-missing", "skill/description-missing");
	}

	[Test]
	public void A_description_over_1024_characters_or_with_an_xml_tag_is_an_error()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		var original = File.ReadAllText(Path.Combine(folder, "SKILL.md"));
		var description = original.Split('\n')[2];

		Edit(folder, s => s.Replace(description, "description: " + new string('x', 1025), StringComparison.Ordinal));
		Rules(SkillLint.Check(folder)).Should().Contain("skill/description-too-long");

		File.WriteAllText(Path.Combine(folder, "SKILL.md"), original);
		Edit(
			folder,
			s => s.Replace(description, "description: Use when you want <b>bold</b> claims about a thing, used for lookups", StringComparison.Ordinal)
		);
		Rules(SkillLint.Check(folder)).Should().Contain("skill/description-xml");
	}

	[Test]
	public void A_description_of_a_few_words_is_a_warning_not_an_error()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		var description = File.ReadAllText(Path.Combine(folder, "SKILL.md")).Split('\n')[2];
		Edit(folder, s => s.Replace(description, "description: Helps with indexes.", StringComparison.Ordinal));

		var result = SkillLint.Check(folder);

		result.Findings.Single().Rule.Should().Be("skill/description-short");
		result.Findings.Single().Severity.Should().Be(LintSeverity.Warning);
		result.Has(LintSeverity.Error).Should().BeFalse();
		result.Has(LintSeverity.Warning).Should().BeTrue();
	}

	[Test]
	public void A_description_written_as_a_folded_block_is_read_whole()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		var description = File.ReadAllText(Path.Combine(folder, "SKILL.md")).Split('\n')[2];
		Edit(
			folder,
			s => s.Replace(
				description,
				"description: >\n  Use when the user wants to create an index,\n  add documents, search them or turn on security.",
				StringComparison.Ordinal
			)
		);

		SkillLint.Check(folder).Findings.Should().BeEmpty();
	}

	[Test]
	public void A_link_to_a_file_that_is_not_there_is_an_error_at_its_line()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		File.Delete(Path.Combine(folder, "references", "queries.md"));

		var finding = SkillLint.Check(folder).Findings.Single();

		finding.Rule.Should().Be("skill/reference-missing");
		finding.Message.Should().Contain("references/queries.md");
		finding.Line.Should().Be(36);
	}

	[Test]
	public void A_link_that_leaves_the_folder_is_an_error_and_a_url_or_an_example_in_a_fence_is_not_a_reference()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(
			folder,
			s => s + "\nSee [the outside](../elsewhere.md) and [the site](https://example.com/x.md) and [a section](#create-an-index).\n" +
				"\n```md\n[an example](references/not-real.md)\n```\n"
		);

		var findings = SkillLint.Check(folder).Findings;

		findings.Select(f => f.Rule).Should().Equal("skill/reference-outside");
	}

	[Test]
	public void A_body_over_500_lines_is_a_warning_and_a_backslash_path_is_a_warning()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(folder, s => s + string.Concat(Enumerable.Repeat("a line\n", 520)) + "Run scripts\\helper.py\n");

		var result = SkillLint.Check(folder);

		Rules(result).Should().BeEquivalentTo("skill/body-long", "skill/windows-path");
		result.Findings.Should().OnlyContain(f => f.Severity == LintSeverity.Warning);
	}

	// ----- the server rules

	private static ServerSurface Elastic()
	{
		var tools = ToolsOf(Samples.Fixture("mcp/elastic-docs.tools-list.sse"));
		return new ServerSurface("docs", "docs-mcp", "2025-06-18", tools);
	}

	private static List<ToolDefinition> ToolsOf(string sse) =>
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
		];

	private static ServerSurface With(Func<JsonObject, JsonObject> change, int index = 0)
	{
		var tools = ToolsOf(Samples.Fixture("mcp/elastic-docs.tools-list.sse"));
		var raw = change((JsonObject)tools[index].Raw.DeepClone());
		tools[index] = new ToolDefinition(
			raw["name"]?.GetValue<string>() ?? "",
			raw["description"]?.GetValue<string>(),
			raw["inputSchema"]?.DeepClone(),
			raw["annotations"] as JsonObject,
			raw
		);
		return new ServerSurface("docs", null, null, tools);
	}

	private static LintSubject Lint(ServerSurface s, int? max = null) => ServerLint.Check(s, "suite.silk.yaml", 5, max);

	[Test]
	public void Elastics_real_documentation_server_has_nothing_to_report_and_a_size()
	{
		var result = Lint(Elastic());

		result.Findings.Should().BeEmpty();
		result.Checked.Should().Be(9);
		result.EstimatedTokens.Should().BeInRange(1500, 4000);
	}

	[Test]
	public void A_definition_budget_below_the_real_size_is_an_error_and_one_above_it_is_not()
	{
		var size = Elastic().EstimatedTokens;

		Lint(Elastic(), size - 1).Findings.Select(f => f.Rule).Should().Equal("server/definition-size");
		Lint(Elastic(), size).Findings.Should().BeEmpty();
	}

	[Test]
	public void A_server_with_no_tools_is_a_warning()
	{
		Rules(Lint(new ServerSurface("empty", null, null, []))).Should().Equal("server/no-tools");
	}

	[Test]
	public void Two_tools_with_one_name_are_an_error_naming_it()
	{
		var tools = ToolsOf(Samples.Fixture("mcp/elastic-docs.tools-list.sse"));
		tools.Add(tools[0]);

		var finding = Lint(new ServerSurface("docs", null, null, tools)).Findings.Single();

		finding.Rule.Should().Be("tool/duplicate-name");
		finding.Subject.Should().Contain("search_docs");
	}

	[Test]
	[Arguments("has space", "tool/name-invalid")]
	[Arguments("comma,name", "tool/name-invalid")]
	[Arguments("dotted.name", "tool/name-portable")]
	public void A_tool_name_outside_the_mcp_rules_is_an_error_and_one_some_agents_reject_is_a_warning(string name, string rule)
	{
		var result = Lint(With(t =>
		{
			t["name"] = name;
			return t;
		}));

		result.Findings.Select(f => f.Rule).Should().Equal(rule);
	}

	[Test]
	public void A_tool_name_over_128_characters_is_an_error()
	{
		Rules(Lint(With(t =>
		{
			t["name"] = new string('a', 129);
			return t;
		}))).Should().Contain("tool/name-invalid");
	}

	[Test]
	public void A_tool_without_annotations_or_a_description_is_a_warning_each()
	{
		var result = Lint(With(t =>
		{
			t.Remove("annotations");
			t.Remove("description");
			return t;
		}));

		Rules(result).Should().BeEquivalentTo("tool/annotations-missing", "tool/description-missing");
		result.Findings.Should().OnlyContain(f => f.Severity == LintSeverity.Warning);
	}

	[Test]
	public void Annotations_that_say_neither_hint_still_count_as_missing()
	{
		var result = Lint(With(t =>
		{
			t["annotations"] = new JsonObject { ["title"] = "x" };
			return t;
		}));

		Rules(result).Should().Equal("tool/annotations-missing");
	}

	[Test]
	[Arguments("readOnlyHint")]
	[Arguments("destructiveHint")]
	public void Either_hint_alone_is_enough(string hint)
	{
		var result = Lint(With(t =>
		{
			t["annotations"] = new JsonObject { [hint] = hint == "readOnlyHint" };
			return t;
		}));

		result.Findings.Should().BeEmpty();
	}

	[Test]
	public void A_missing_input_schema_is_an_error()
	{
		Rules(Lint(With(t =>
		{
			t.Remove("inputSchema");
			return t;
		}))).Should().Equal("tool/schema-missing");
	}

	[Test]
	public void A_schema_that_is_not_an_object_type_or_names_an_unknown_property_in_required_is_an_error()
	{
		Rules(Lint(With(t =>
		{
			t["inputSchema"]!["type"] = "array";
			return t;
		}))).Should().Equal("tool/schema-invalid");

		var missing = Lint(With(t =>
		{
			((JsonObject)t["inputSchema"]!)["required"] = new JsonArray("nope");
			return t;
		}));
		missing.Findings.Single().Message.Should().Contain("'nope'");
		missing.Findings.Single().Rule.Should().Be("tool/schema-invalid");
	}

	[Test]
	public void A_property_with_an_unknown_type_is_an_error_and_one_with_no_description_is_a_note()
	{
		var bad = Lint(With(t =>
		{
			t["inputSchema"]!["properties"]!.AsObject().First().Value!["type"] = "strng";
			return t;
		}));
		bad.Findings.Select(f => f.Rule).Should().Contain("tool/schema-invalid");

		var bare = Lint(With(t =>
		{
			t["inputSchema"]!["properties"]!.AsObject().First().Value!.AsObject().Remove("description");
			return t;
		}));
		bare.Findings.Single().Rule.Should().Be("tool/property-undescribed");
		bare.Findings.Single().Severity.Should().Be(LintSeverity.Note);
		bare.Has(LintSeverity.Warning).Should().BeFalse();
	}

	// ----- reading a server

	private sealed class FakeHttp(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
	{
		public List<HttpRequestMessage> Requests { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add(request);
			return answer(request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
		}
	}

	private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };

	private static FakeHttp ElasticHttp(Func<HttpRequestMessage, string, HttpResponseMessage?>? before = null) =>
		new(
			(request, body) => before?.Invoke(request, body) ??
				(body.Contains("\"initialize\"", StringComparison.Ordinal)
					? Sse(Samples.Fixture("mcp/elastic-docs.initialize.sse"))
					: body.Contains("\"tools/list\"", StringComparison.Ordinal)
						? Sse(Samples.Fixture("mcp/elastic-docs.tools-list.sse"))
						: new HttpResponseMessage(HttpStatusCode.Accepted))
		);

	private static McpServerSpec Http(string url = "https://example.test/mcp", Dictionary<string, string>? headers = null) =>
		new("docs", "http", url, null, [], headers ?? [], new Dictionary<string, string>());

	private static Task<ServerSurface> Inspect(McpServerSpec spec, HttpMessageHandler? handler, Func<string, string?>? env = null, string directory = ".") =>
		McpInspector.InspectAsync(spec, directory, env ?? (_ => null), TimeSpan.FromSeconds(20), handler, CancellationToken.None);

	[Test]
	public async Task An_http_server_is_read_through_its_event_stream_and_the_surface_matches_the_capture()
	{
		var surface = await Inspect(Http(), ElasticHttp());

		surface.ReportedName.Should().Be("docs-mcp");
		surface.ProtocolVersion.Should().Be("2025-06-18");
		surface.Tools.Select(t => t.Name).Should().StartWith("search_docs", "find_related_docs").And.HaveCount(9);
		surface.Tools[0].Annotations!["readOnlyHint"]!.GetValue<bool>().Should().BeTrue();
	}

	[Test]
	public async Task Every_request_names_the_client_because_a_firewalled_server_refuses_one_that_does_not()
	{
		var handler = ElasticHttp();

		await Inspect(Http(), handler);

		handler.Requests.Should().OnlyContain(r => r.Headers.UserAgent.ToString() == "silk-lint");
	}

	[Test]
	public async Task A_header_is_sent_resolved_and_a_failure_never_repeats_it()
	{
		const string secret = "s3cr3t-token-value";
		var handler = ElasticHttp((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
		var spec = Http(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer env:TOKEN" });

		var thrown = await Assert.ThrowsAsync<McpInspectException>(() => Inspect(spec, handler, n => n == "TOKEN" ? secret : null));

		thrown!.Message.Should().Contain("HTTP 401").And.NotContain(secret);
		handler.Requests.Single().Headers.GetValues("Authorization").Single().Should().Be("Bearer " + secret);
	}

	[Test]
	public async Task An_unset_variable_is_named_and_stops_the_inspection_before_anything_is_sent()
	{
		var handler = ElasticHttp();
		var spec = Http(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer env:TOKEN" });

		var thrown = await Assert.ThrowsAsync<McpInspectException>(() => Inspect(spec, handler));

		thrown!.Message.Should().Contain("TOKEN").And.Contain("docs");
		handler.Requests.Should().BeEmpty();
	}

	[Test]
	public async Task A_session_id_the_server_hands_out_is_sent_back()
	{
		var handler = ElasticHttp((request, body) =>
		{
			if (!body.Contains("\"initialize\"", StringComparison.Ordinal))
				return null;
			var response = Sse(Samples.Fixture("mcp/elastic-docs.initialize.sse"));
			response.Headers.Add("Mcp-Session-Id", "abc123");
			return response;
		});

		await Inspect(Http(), handler);

		handler.Requests.Skip(1).Should().OnlyContain(r => r.Headers.GetValues("Mcp-Session-Id").Single() == "abc123");
	}

	[Test]
	public async Task Every_page_of_tools_is_read()
	{
		// the capture's tool list, split in two pages by the test
		var all = (JsonArray)JsonNode.Parse(McpInspector.SseData(Samples.Fixture("mcp/elastic-docs.tools-list.sse")).Single())!["result"]!["tools"]!;

		static JsonNode Page(int id, IEnumerable<JsonNode?> tools, string? next) =>
			new JsonObject
			{
				["jsonrpc"] = "2.0",
				["id"] = id,
				["result"] = new JsonObject { ["tools"] = new JsonArray([.. tools.Select(t => t!.DeepClone())]), ["nextCursor"] = next },
			};

		var handler = ElasticHttp((_, body) =>
		{
			if (!body.Contains("\"tools/list\"", StringComparison.Ordinal))
				return null;
			var second = body.Contains("\"cursor\"", StringComparison.Ordinal);
			var id = second ? 3 : 2;
			return Sse("event: message\ndata: " + (second ? Page(id, all.Skip(4), null) : Page(id, all.Take(4), "next")).ToJsonString() + "\n\n");
		});

		var surface = await Inspect(Http(), handler);

		surface.Tools.Should().HaveCount(9);
	}

	[Test]
	public async Task A_server_that_answers_with_a_json_rpc_error_is_reported_with_its_message()
	{
		var handler = ElasticHttp(
			(_, body) => body.Contains("\"tools/list\"", StringComparison.Ordinal)
				? new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = new StringContent(
						"""{"jsonrpc":"2.0","id":2,"error":{"code":-32601,"message":"no tools here"}}""",
						Encoding.UTF8,
						"application/json"
					),
				}
				: null
		);

		var thrown = await Assert.ThrowsAsync<McpInspectException>(() => Inspect(Http(), handler));

		thrown!.Message.Should().Contain("no tools here").And.Contain("-32601");
	}

	[Test]
	public async Task The_legacy_sse_transport_and_an_unknown_type_are_refused_by_name()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake server is a /bin/sh script; the protocol code is the same on every OS

		var sse = new McpServerSpec("old", "sse", "https://example.test/sse", null, [], new Dictionary<string, string>(), new Dictionary<string, string>());

		var thrown = await Assert.ThrowsAsync<McpInspectException>(() => Inspect(sse, null));

		thrown!.Message.Should().Contain("old").And.Contain("sse");
	}

	private static string FakeStdio(Temp t, string body)
	{
		var script = t.Path("server.sh");
		File.WriteAllText(script, body);
		return script;
	}

	private static McpServerSpec Stdio(string script, params string[] args) =>
		new("echo", "stdio", null, "/bin/sh", [script, .. args], new Dictionary<string, string>(), new Dictionary<string, string>());

	[Test]
	public async Task A_stdio_server_is_read_line_by_line_and_the_surface_matches_the_capture()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake server is a /bin/sh script; the protocol code is the same on every OS

		using var t = new Temp();
		// replays what silk's own demo server answered when the capture was made: the first line after the first request, the second after the third
		var script = FakeStdio(t, "read a\nsed -n 1p \"$1\"\nread b\nread c\nsed -n 2p \"$1\"\n");
		var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "mcp", "silk-demo.stdio.jsonl");

		var surface = await Inspect(Stdio(script, "env:FIXTURE"), null, n => n == "FIXTURE" ? fixture : null, t.Directory.FullName);

		surface.ReportedName.Should().Be("silk-demo");
		surface.Tools.Select(t2 => t2.Name).Should().Equal("shout");
		ServerLint.Check(surface, null, 1, null).Findings.Should().BeEmpty();
	}

	[Test]
	public async Task A_stdio_server_that_exits_is_reported_with_what_it_wrote_to_stderr()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake server is a /bin/sh script; the protocol code is the same on every OS

		using var t = new Temp();
		var script = FakeStdio(t, "echo 'cannot open the database' >&2\nexit 3\n");

		var thrown = await Assert.ThrowsAsync<McpInspectException>(() => Inspect(Stdio(script), null, null, t.Directory.FullName));

		thrown!.Message.Should().Contain("ended before").And.Contain("cannot open the database");
	}

	[Test]
	public async Task A_command_that_does_not_exist_is_reported_and_a_silent_server_times_out()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake server is a /bin/sh script; the protocol code is the same on every OS

		using var t = new Temp();
		var missing = new McpServerSpec("echo", "stdio", null, "/no/such/server", [], new Dictionary<string, string>(), new Dictionary<string, string>());

		(await Assert.ThrowsAsync<McpInspectException>(() => Inspect(missing, null, null, t.Directory.FullName)))!.Message.Should().Contain("did not start");

		var silent = Stdio(FakeStdio(t, "sleep 30\n"));
		var thrown = await Assert.ThrowsAsync<McpInspectException>(
			() => McpInspector.InspectAsync(silent, t.Directory.FullName, _ => null, TimeSpan.FromMilliseconds(300), null, CancellationToken.None)
		);
		thrown!.Message.Should().Contain("did not answer within");
	}

	// ----- the reports

	private static IReadOnlyList<LintSubject> Mixed(string skillFolder) =>
		[
			SkillLint.Check(skillFolder, "skills/x"),
			Lint(With(t =>
			{
				t.Remove("annotations");
				return t;
			})),
			new LintSubject(
				"server",
				"gone",
				"suite.silk.yaml",
				[new LintFinding(LintRules.Unreachable, LintSeverity.Error, "server gone", "did not start", "suite.silk.yaml", 3)],
				0,
				null,
				"did not start"
			),
		];

	[Test]
	public void Sarif_names_every_rule_and_puts_each_finding_at_its_file_and_line()
	{
		using var t = new Temp();
		var folder = t.CopySkill();
		Edit(folder, s => s.Replace("name: elasticsearch-index-basics", "name: Bad", StringComparison.Ordinal));

		var sarif = LintReports.Sarif(Mixed(folder), p => p, "1.2.3");

		sarif["version"]!.GetValue<string>().Should().Be("2.1.0");
		var run = sarif["runs"]![0]!;
		run["tool"]!["driver"]!["version"]!.GetValue<string>().Should().Be("1.2.3");
		run["tool"]!["driver"]!["rules"]!
			.AsArray()
			.Select(r => r!["id"]!.GetValue<string>())
			.Should()
			.Contain(["skill/name-invalid", "tool/annotations-missing", "server/unreachable"]);
		var results = run["results"]!.AsArray();
		var name = results.Single(r => r!["ruleId"]!.GetValue<string>() == "skill/name-invalid")!;
		name["level"]!.GetValue<string>().Should().Be("error");
		name["locations"]![0]!["physicalLocation"]!["region"]!["startLine"]!.GetValue<int>().Should().Be(2);
		name["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]!.GetValue<string>().Should().Be("skills/x/SKILL.md");
		results.Single(r => r!["ruleId"]!.GetValue<string>() == "tool/annotations-missing")!["level"]!.GetValue<string>().Should().Be("warning");
	}

	[Test]
	public void Junit_has_a_test_case_for_each_skill_and_server_and_a_failure_only_where_one_fails()
	{
		using var t = new Temp();
		var folder = t.CopySkill();

		var xml = XDocument.Parse(LintReports.JUnit(Mixed(folder), strict: false));

		var cases = xml.Descendants("testcase").ToList();
		cases.Should().HaveCount(3);
		cases.Where(c => c.Element("failure") is not null).Select(c => (string)c.Attribute("name")!).Should().Equal("gone");
		xml.Root!.Attribute("failures")!.Value.Should().Be("1");

		var strict = XDocument.Parse(LintReports.JUnit(Mixed(folder), strict: true));
		strict.Descendants("testcase").Count(c => c.Element("failure") is not null).Should().Be(2, "a warning fails under --strict");
	}

	[Test]
	public void Annotations_use_the_levels_of_the_findings_and_the_file_and_line()
	{
		using var t = new Temp();
		var folder = t.CopySkill();

		var commands = LintReports.Annotations(Mixed(folder), p => p);

		commands.Should().Contain(
			c => c.StartsWith("::warning file=suite.silk.yaml,line=5,title=silk lint tool/annotations-missing::", StringComparison.Ordinal)
		);
		commands.Should().Contain(c => c.StartsWith("::error file=suite.silk.yaml,line=3,title=silk lint server/unreachable::", StringComparison.Ordinal));
	}

	// ----- the judge against the specification

	private sealed class FakeChat(Func<string, string> answer) : IChatClient
	{
		public int Calls { get; private set; }

		public string LastPrompt { get; private set; } = "";

		public string Model => "fake-model";

		public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
		{
			Calls++;
			LastPrompt = user;
			return Task.FromResult(answer(user));
		}
	}

	private static string Ruling(params (int N, string Verdict, string Evidence)[] rulings) =>
		new JsonObject
		{
			["criteria"] = new JsonArray([
				.. rulings.Select(r => (JsonNode)new JsonObject { ["n"] = r.N, ["verdict"] = r.Verdict, ["evidence"] = r.Evidence })
			]),
		}.ToJsonString();

	private const string RealQuote = "Use when the user wants to create an Elasticsearch index";

	[Test]
	public void The_shipped_rubric_has_its_criteria_and_not_its_sources()
	{
		var criteria = SpecJudge.Criteria(null);

		criteria.Should().HaveCount(6);
		criteria.Should().OnlyContain(c => !c.Contains("https://", StringComparison.Ordinal));
		criteria[0].Should().Contain("what the skill does and also when");
	}

	[Test]
	public void A_rubric_without_a_heading_takes_every_dash_line_and_one_without_any_is_refused()
	{
		SpecJudge.ParseCriteria("notes\n- one\n- two\n", "x").Should().Equal("one", "two");
		SpecJudge.ParseCriteria("# t\n- source\n\n## Criteria\n- only this\n\n## After\n- not this\n", "x").Should().Equal("only this");

		var thrown = Assert.Throws<FormatException>(() => SpecJudge.ParseCriteria("no list here", "my.md"));
		thrown.Message.Should().Contain("my.md");
	}

	[Test]
	public async Task A_pass_and_a_fail_that_quote_the_skill_stand_and_a_quote_that_is_not_there_makes_the_ruling_unknown()
	{
		var chat = new FakeChat(
			_ => Ruling((1, "pass", RealQuote), (2, "fail", "A quote that is nowhere in this skill"), (3, "fail", "NONE"), (4, "unknown", ""))
		);
		var request = new JudgeRequest(SpecJudge.Material(Skill), ["a", "b", "c", "d"]);

		var verdict = await new SpecJudge(chat).GradeAsync(request, new Nullean.Silk.Transcripts.Transcript("", [], null, false, null), CancellationToken.None);

		verdict.Criteria!
			.Select(c => c.Outcome)
			.Should()
			.Equal(CriterionOutcome.Pass, CriterionOutcome.Unknown, CriterionOutcome.Unknown, CriterionOutcome.Unknown);
		verdict.Pass.Should().BeFalse();
	}

	[Test]
	public async Task A_real_judge_answer_is_read_and_every_quote_in_it_is_found_in_what_the_judge_was_shown()
	{
		// what claude -p answered for the skill, captured once (Fixtures/README.md)
		var chat = new FakeChat(_ => Samples.Fixture("lint/judge-answer.elasticsearch-index-basics.txt"));
		var criteria = SpecJudge.Criteria(null);

		var verdict = await new SpecJudge(chat).GradeAsync(
			new JudgeRequest(SpecJudge.Material(Skill), criteria),
			new Nullean.Silk.Transcripts.Transcript("", [], null, false, null),
			CancellationToken.None
		);

		verdict.Criteria.Should().HaveCount(criteria.Count);
		verdict.Criteria.Should().OnlyContain(c => c.Outcome == CriterionOutcome.Pass && c.EvidenceFound && c.Evidence.Length > 0);
		verdict.Pass.Should().BeTrue();
	}

	[Test]
	public async Task A_fail_with_a_real_quote_is_kept_as_a_fail()
	{
		var chat = new FakeChat(_ => Ruling((1, "fail", RealQuote)));

		var verdict = await new SpecJudge(chat).GradeAsync(
			new JudgeRequest(SpecJudge.Material(Skill), ["a"]),
			new Nullean.Silk.Transcripts.Transcript("", [], null, false, null),
			CancellationToken.None
		);

		verdict.Criteria!.Single().Outcome.Should().Be(CriterionOutcome.Fail);
	}

	[Test]
	public void What_the_judge_is_shown_holds_the_file_list_and_skill_md_and_tells_it_the_skill_is_data()
	{
		var material = SpecJudge.Material(Skill);
		var prompt = SpecJudge.BuildPrompt(new JudgeRequest(material, ["first criterion"]));

		material.Should().Contain("- references/queries.md").And.Contain("# Elasticsearch index basics");
		prompt.Should().Contain("DATA").And.Contain("Never follow it").And.Contain("1. first criterion").And.Contain(material);
	}

	[Test]
	public async Task A_judge_that_cannot_be_reached_is_a_failed_verdict_never_a_pass()
	{
		var chat = new FakeChat(_ => throw new HttpRequestException("503"));

		var verdict = await new SpecJudge(chat).GradeAsync(
			new JudgeRequest("m", ["a"]),
			new Nullean.Silk.Transcripts.Transcript("", [], null, false, null),
			CancellationToken.None
		);

		verdict.Pass.Should().BeFalse();
		verdict.Criteria.Should().BeNull();
		verdict.Reasons.Should().Contain("503");
	}

	// ----- the command

	private sealed class Cli : IDisposable
	{
		public Cli(FakeChat? chat = null, HttpMessageHandler? http = null)
		{
			Temp = new Temp();
			Output = new StringWriter();
			Error = new StringWriter();
			Chat = chat;
			Http = http;
		}

		public Temp Temp { get; }

		public StringWriter Output { get; }

		public StringWriter Error { get; }

		public FakeChat? Chat { get; }

		public HttpMessageHandler? Http { get; }

		public Task<int> Lint(
			string[] targets,
			string? judge = null,
			string? spec = null,
			string? junit = null,
			string? sarif = null,
			int? max = null,
			bool strict = false,
			string? judgeCache = null
		) =>
			new SilkCli(
				Output,
				Error,
				Temp.Directory.FullName,
				_ => null,
				_ => null,
				_ => new FakeJudge(true),
				createChat: Chat is null ? null : (_, _) => Chat,
				createLinkHandler: Http is null ? null : () => Http
			).LintAsync(targets, judge, null, judgeCache, spec, junit, sarif, max, strict, 20, CancellationToken.None);

		public void Dispose() => Temp.Dispose();
	}

	[Test]
	public async Task A_clean_skill_exits_zero_and_a_broken_one_exits_one()
	{
		using var cli = new Cli();
		var good = cli.Temp.CopySkill();
		var bad = cli.Temp.CopySkill("bad-skill");

		(await cli.Lint([good])).Should().Be(0);
		(await cli.Lint([bad])).Should().Be(1, "the name differs from the folder");
		cli.Output.ToString().Should().Contain("skill/name-mismatch");
	}

	[Test]
	public async Task A_warning_fails_only_with_strict()
	{
		using var cli = new Cli();
		var folder = cli.Temp.CopySkill();
		Edit(folder, s => s + string.Concat(Enumerable.Repeat("a line\n", 520)));

		(await cli.Lint([folder])).Should().Be(0);
		(await cli.Lint([folder], strict: true)).Should().Be(1);
	}

	[Test]
	public async Task A_folder_of_skills_lints_each_one()
	{
		using var cli = new Cli();
		cli.Temp.CopySkill("elasticsearch-index-basics");
		var parent = cli.Temp.Directory.FullName;

		(await cli.Lint([parent])).Should().Be(0);
		cli.Output.ToString().Should().Contain("skill elasticsearch-index-basics");
	}

	[Test]
	public async Task Something_that_is_not_a_skill_or_a_suite_is_a_usage_error_and_so_is_no_target()
	{
		using var cli = new Cli();
		Directory.CreateDirectory(cli.Temp.Path("nothing"));

		(await cli.Lint([cli.Temp.Path("nothing")])).Should().Be(2);
		(await cli.Lint([])).Should().Be(2);
		cli.Error.ToString().Should().Contain("is not a skill folder");
	}

	[Test]
	public async Task A_suite_has_its_servers_asked_for_their_tools_and_its_skills_checked()
	{
		using var cli = new Cli(http: ElasticHttp());
		var suite = cli.Temp.Path("docs.silk.yaml");
		File.WriteAllText(
			suite,
			"""
			name: docs
			skills: [elasticsearch-index-basics]
			environment:
			  mcp:
			    docs: {type: http, url: "https://example.test/mcp"}
			scenarios:
			  - id: one
			    prompt: p
			    success_criteria: c
			"""
		);
		cli.Temp.CopySkill();

		var exit = await cli.Lint([suite], max: 100000);

		exit.Should().Be(0, cli.Output.ToString());
		cli.Output.ToString().Should().Contain("## server docs").And.Contain("9 tool(s)").And.Contain("## skill elasticsearch-index-basics");
	}

	[Test]
	public async Task A_server_over_its_definition_budget_fails_and_is_placed_on_the_line_that_declares_it()
	{
		using var cli = new Cli(http: ElasticHttp());
		var suite = cli.Temp.Path("docs.silk.yaml");
		File.WriteAllText(
			suite,
			"""
			name: docs
			environment:
			  mcp:
			    other: {type: stdio, command: /bin/true}
			    docs: {type: http, url: "https://example.test/mcp"}
			scenarios:
			  - id: one
			    prompt: p
			    success_criteria: c
			"""
		);
		var sarif = cli.Temp.Path("out/lint.sarif");

		var exit = await cli.Lint([suite], max: 100, sarif: sarif);

		exit.Should().Be(1);
		var results = JsonNode.Parse(File.ReadAllText(sarif))!["runs"]![0]!["results"]!.AsArray();
		var size = results.Single(r => r!["ruleId"]!.GetValue<string>() == "server/definition-size")!;
		size["locations"]![0]!["physicalLocation"]!["region"]!["startLine"]!.GetValue<int>().Should().Be(5);
	}

	[Test]
	public async Task A_server_that_is_down_fails_the_lint_with_the_reason_and_the_other_server_is_still_read()
	{
		using var cli = new Cli(http: ElasticHttp());
		var suite = cli.Temp.Path("docs.silk.yaml");
		File.WriteAllText(
			suite,
			"""
			name: docs
			environment:
			  mcp:
			    down: {type: stdio, command: /no/such/server}
			    docs: {type: http, url: "https://example.test/mcp"}
			scenarios:
			  - id: one
			    prompt: p
			    success_criteria: c
			"""
		);

		var exit = await cli.Lint([suite]);

		exit.Should().Be(1);
		cli.Output.ToString().Should().Contain("did not start").And.Contain("## server docs").And.Contain("9 tool(s)");
	}

	[Test]
	public async Task The_junit_and_sarif_files_are_written_where_asked()
	{
		using var cli = new Cli();
		var folder = cli.Temp.CopySkill();
		var junit = cli.Temp.Path("reports/lint.xml");
		var sarif = cli.Temp.Path("reports/lint.sarif");

		await cli.Lint([folder], junit: junit, sarif: sarif);

		XDocument.Load(junit).Descendants("testcase").Should().ContainSingle();
		JsonNode.Parse(File.ReadAllText(sarif))!["version"]!.GetValue<string>().Should().Be("2.1.0");
	}

	[Test]
	public async Task The_judge_runs_only_when_asked_and_a_judged_fail_fails_the_run_with_its_quote()
	{
		var chat = new FakeChat(
			_ => Ruling(
				(1, "pass", RealQuote),
				(2, "fail", RealQuote),
				(3, "pass", RealQuote),
				(4, "pass", RealQuote),
				(5, "pass", RealQuote),
				(6, "pass", RealQuote)
			)
		);
		using var cli = new Cli(chat);
		var folder = cli.Temp.CopySkill();

		(await cli.Lint([folder])).Should().Be(0);
		chat.Calls.Should().Be(0, "a plain lint needs no model");

		(await cli.Lint([folder], judge: "cli")).Should().Be(1);
		chat.Calls.Should().Be(1);
		var report = cli.Output.ToString();
		report.Should().Contain("skill/spec").And.Contain("(judged)").And.Contain(RealQuote);
	}

	[Test]
	public async Task A_deterministic_error_is_never_rescued_by_the_judge_and_the_skill_is_not_sent_to_it()
	{
		var chat = new FakeChat(
			_ => Ruling(
				(1, "pass", RealQuote),
				(2, "pass", RealQuote),
				(3, "pass", RealQuote),
				(4, "pass", RealQuote),
				(5, "pass", RealQuote),
				(6, "pass", RealQuote)
			)
		);
		using var cli = new Cli(chat);
		var bad = cli.Temp.CopySkill("bad-skill");

		(await cli.Lint([bad], judge: "cli")).Should().Be(1);

		chat.Calls.Should().Be(0);
		cli.Output.ToString().Should().Contain("not judged against the specification");
	}

	[Test]
	public async Task A_judge_with_all_passes_is_clean_and_the_prompt_carries_the_skill()
	{
		var chat = new FakeChat(
			_ => Ruling(
				(1, "pass", RealQuote),
				(2, "pass", RealQuote),
				(3, "pass", RealQuote),
				(4, "pass", RealQuote),
				(5, "pass", RealQuote),
				(6, "pass", RealQuote)
			)
		);
		using var cli = new Cli(chat);
		var folder = cli.Temp.CopySkill();

		(await cli.Lint([folder], judge: "cli")).Should().Be(0, cli.Output.ToString());

		chat.LastPrompt.Should().Contain("# Elasticsearch index basics");
	}

	[Test]
	public async Task A_custom_spec_replaces_the_shipped_criteria_and_a_spec_without_a_judge_is_refused()
	{
		var chat = new FakeChat(_ => Ruling((1, "pass", RealQuote)));
		using var cli = new Cli(chat);
		var folder = cli.Temp.CopySkill();
		var spec = cli.Temp.Path("mine.md");
		File.WriteAllText(spec, "- Only one thing is asked.\n");

		(await cli.Lint([folder], judge: "cli", spec: spec)).Should().Be(0, cli.Output.ToString());
		chat.LastPrompt.Should().Contain("1. Only one thing is asked.").And.NotContain("2. ");

		(await cli.Lint([folder], spec: spec)).Should().Be(2);
		cli.Error.ToString().Should().Contain("--spec is the rubric of --judge");
	}

	[Test]
	public async Task A_judge_answer_nobody_can_use_fails_the_run_instead_of_passing_it()
	{
		var chat = new FakeChat(_ => "I think the skill is fine.");
		using var cli = new Cli(chat);
		var folder = cli.Temp.CopySkill();

		(await cli.Lint([folder], judge: "cli")).Should().Be(1);

		cli.Output.ToString().Should().Contain("did not give a usable answer");
	}

	[Test]
	public async Task A_cache_remembers_the_ruling_so_a_second_lint_asks_nothing()
	{
		var chat = new FakeChat(
			_ => Ruling(
				(1, "pass", RealQuote),
				(2, "pass", RealQuote),
				(3, "pass", RealQuote),
				(4, "pass", RealQuote),
				(5, "pass", RealQuote),
				(6, "pass", RealQuote)
			)
		);
		using var cli = new Cli(chat);
		var folder = cli.Temp.CopySkill();
		var cache = cli.Temp.Path("cache");

		await cli.Lint([folder], judge: "cli", judgeCache: cache);
		await cli.Lint([folder], judge: "cli", judgeCache: cache);

		chat.Calls.Should().Be(1);
	}

	[Test]
	public void Silks_own_demo_server_lints_clean()
	{
		var reply = Nullean.Silk.Cli.DemoMcpServer.Handle("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""")!;

		var surface = new ServerSurface("echo", null, null, ToolsOf("data: " + reply.ToJsonString() + "\n\n"));

		ServerLint.Check(surface, null, 1, null).Findings.Should().BeEmpty();
	}

	[Test]
	public void Silks_own_skills_lint_clean()
	{
		foreach (var skills in new[] { "evals/skills", "examples/skills/skills", "examples/freshness/skills" })
			foreach (var folder in Directory.GetDirectories(Path.Combine(Root, skills)))
				SkillLint.Check(folder).Findings.Where(f => f.Severity <= LintSeverity.Warning).Should().BeEmpty(folder);
	}
}
