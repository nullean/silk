using System.Text.Json.Nodes;
using AwesomeAssertions;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Running;

namespace Nullean.Silk.Tests;

/// <summary>Runs <see cref="ClaudeRunner"/> against a fake claude script that records how it was called and prints a real captured stream.</summary>
public class ClaudeRunnerTests
{
	private const string FakeClaude =
		"""
		#!/bin/sh
		printf '%s\n' "$@" > "$SILK_FAKE_DIR/args.txt"
		pwd > "$SILK_FAKE_DIR/cwd.txt"
		while [ $# -gt 0 ]; do
		  if [ "$1" = "--mcp-config" ]; then cp "$2" "$SILK_FAKE_DIR/mcp-seen.json"; echo "$2" > "$SILK_FAKE_DIR/mcp-path.txt"; fi
		  shift
		done
		cat "$SILK_FAKE_DIR/stream.jsonl"
		""";

	[Test]
	public async Task It_runs_claude_with_only_the_suites_servers_and_the_documented_flags_then_removes_the_credentials_file()
	{
		if (OperatingSystem.IsWindows())
			return; // the fake is a POSIX script

		var fake = Directory.CreateTempSubdirectory("silk-fake-claude-");
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var script = Path.Combine(fake.FullName, "claude");
			File.WriteAllText(script, FakeClaude);
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Samples.Fixture("claude/shout.stream.jsonl"));
			var server = new ResolvedMcpServer(
				"es",
				"http",
				"https://x/mcp",
				null,
				[],
				new Dictionary<string, string> { ["Authorization"] = "Bearer s3cret" },
				new Dictionary<string, string>()
			);
			var spec = new TrialSpec(
				"say hi",
				work.FullName,
				[server],
				7,
				TimeSpan.FromSeconds(30),
				new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName }
			);

			var transcript = await new ClaudeRunner(script).RunAsync(spec, CancellationToken.None);

			transcript.RunFailed.Should().BeFalse(transcript.FailureReason);
			transcript.ToolCalls.Select(c => c.Qualified).Should().Equal("ToolSearch", "echo/shout");
			var args = File.ReadAllLines(Path.Combine(fake.FullName, "args.txt"));
			args.Should().Contain([
				"-p",
				"say hi",
				"--output-format",
				"stream-json",
				"--verbose",
				"--strict-mcp-config",
				"--setting-sources",
				"project,local",
				"--permission-mode",
				"bypassPermissions"
			]);
			args.SkipWhile(a => a != "--max-turns").Skip(1).First().Should().Be("7");
			File.ReadAllText(Path.Combine(fake.FullName, "cwd.txt")).Trim().Should().EndWith(Path.GetFileName(work.FullName));
			JsonNode.Parse(File.ReadAllText(Path.Combine(fake.FullName, "mcp-seen.json")))!["mcpServers"]!["es"]!["headers"]!["Authorization"]!
				.GetValue<string>()
				.Should()
				.Be("Bearer s3cret");
			File
				.Exists(File.ReadAllText(Path.Combine(fake.FullName, "mcp-path.txt")).Trim())
				.Should()
				.BeFalse("the config holds credentials and must not outlive the run");
		}
		finally
		{
			fake.Delete(true);
			work.Delete(true);
		}
	}

	[Test]
	public async Task A_missing_claude_binary_is_a_failed_transcript_not_an_exception()
	{
		var work = Directory.CreateTempSubdirectory("silk-work-");
		try
		{
			var spec = new TrialSpec("p", work.FullName, [], 3, TimeSpan.FromSeconds(5), new Dictionary<string, string>());

			var transcript = await new ClaudeRunner("silk-no-such-claude").RunAsync(spec, CancellationToken.None);

			transcript.RunFailed.Should().BeTrue();
			transcript.FailureReason.Should().Contain("silk-no-such-claude");
		}
		finally
		{
			work.Delete(true);
		}
	}
}
