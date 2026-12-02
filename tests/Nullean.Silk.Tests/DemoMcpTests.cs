using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Running;

namespace Nullean.Silk.Tests;

public class DemoMcpServerTests
{
	private static JsonObject Ask(string request) => DemoMcpServer.Handle(request)!;

	[Test]
	public void Initialize_echoes_the_clients_protocol_version_and_offers_tools()
	{
		var r = Ask("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""");

		r["id"]!.GetValue<int>().Should().Be(1);
		r["result"]!["protocolVersion"]!.GetValue<string>().Should().Be("2024-11-05");
		r["result"]!["capabilities"]!["tools"].Should().NotBeNull();
		r["result"]!["serverInfo"]!["name"]!.GetValue<string>().Should().Be("silk-demo");
	}

	[Test]
	public void Initialize_without_a_version_answers_with_a_default() =>
		Ask("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""")["result"]!["protocolVersion"]!.GetValue<string>().Should().Be("2025-06-18");

	[Test]
	public void The_tool_list_has_exactly_shout_with_a_required_text_string()
	{
		var tools = Ask("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""")["result"]!["tools"]!.AsArray();

		tools.Should().ContainSingle();
		tools[0]!["name"]!.GetValue<string>().Should().Be("shout");
		tools[0]!["inputSchema"]!["required"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("text");
		tools[0]!["inputSchema"]!["properties"]!["text"]!["type"]!.GetValue<string>().Should().Be("string");
	}

	[Test]
	public void Shout_upper_cases_its_text_and_a_string_id_is_echoed_as_a_string()
	{
		var r = Ask("""{"jsonrpc":"2.0","id":"abc","method":"tools/call","params":{"name":"shout","arguments":{"text":"silk é"}}}""");

		r["id"]!.GetValue<string>().Should().Be("abc");
		r["result"]!["content"]![0]!["text"]!.GetValue<string>().Should().Be("SILK É");
		r["result"]!["content"]![0]!["type"]!.GetValue<string>().Should().Be("text");
	}

	[Test]
	public void Shout_without_text_shouts_nothing() =>
		Ask("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"shout","arguments":{}}}""")["result"]!["content"]![0]!["text"]!
			.GetValue<string>()
			.Should()
			.BeEmpty();

	[Test]
	public void An_unknown_tool_is_an_invalid_params_error() =>
		Ask("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"whisper"}}""")["error"]!["code"]!.GetValue<int>().Should().Be(-32602);

	[Test]
	public void Ping_is_answered_with_an_empty_result() => Ask("""{"jsonrpc":"2.0","id":9,"method":"ping"}""")["result"]!.AsObject().Should().BeEmpty();

	[Test]
	public void An_unknown_method_is_method_not_found_and_garbage_is_a_parse_error_with_a_null_id()
	{
		Ask("""{"jsonrpc":"2.0","id":3,"method":"resources/list"}""")["error"]!["code"]!.GetValue<int>().Should().Be(-32601);
		var parse = Ask("not json");
		parse["error"]!["code"]!.GetValue<int>().Should().Be(-32700);
		parse["id"].Should().BeNull();
	}

	[Test]
	public void A_notification_gets_no_answer() => DemoMcpServer.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}""").Should().BeNull();

	[Test]
	public void Run_answers_one_line_per_request_skips_blank_lines_and_stops_at_the_end_of_input()
	{
		var input = new StringReader(
			"""{"jsonrpc":"2.0","id":1,"method":"ping"}""" + "\n\n" + """{"jsonrpc":"2.0","method":"notifications/initialized"}""" + "\n" +
				"""{"jsonrpc":"2.0","id":2,"method":"ping"}""" + "\n"
		);
		var output = new StringWriter();

		DemoMcpServer.Run(input, output);

		var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
		lines.Select(l => JsonNode.Parse(l)!["id"]!.GetValue<int>()).Should().Equal(1, 2);
	}
}

public class SelfCommandTests
{
	[Test]
	public void A_native_silk_is_its_own_file()
	{
		var (command, args) = SelfCommand.Resolve("silk", ["demo-mcp"], "/opt/bin/silk", null);

		command.Should().Be("/opt/bin/silk");
		args.Should().Equal("demo-mcp");
	}

	[Test]
	public void Under_the_dotnet_host_silk_is_dotnet_with_the_assembly_first()
	{
		var (command, args) = SelfCommand.Resolve("silk", ["demo-mcp"], "/usr/local/share/dotnet/dotnet", "/x/silk.dll");

		command.Should().Be("/usr/local/share/dotnet/dotnet");
		args.Should().Equal("/x/silk.dll", "demo-mcp");
	}

	[Test]
	public void The_windows_executable_name_counts_as_silk() =>
		SelfCommand.Resolve("silk", [], "/opt/bin/silk.exe", null).Command.Should().Be("/opt/bin/silk.exe");

	[Test]
	public void Any_other_command_is_left_alone()
	{
		var (command, args) = SelfCommand.Resolve("node", ["a"], "/opt/bin/silk", null);

		command.Should().Be("node");
		args.Should().Equal("a");
	}

	[Test]
	public void An_unrecognised_host_leaves_silk_to_be_found_on_PATH() =>
		SelfCommand.Resolve("silk", ["demo-mcp"], "/tmp/test-host", null).Command.Should().Be("silk");
}
