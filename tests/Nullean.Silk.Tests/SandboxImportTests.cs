using AwesomeAssertions;
using Nullean.Silk.Agents;
using Nullean.Silk.Agents.Acp;
using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Cli;
using Nullean.Silk.Importing;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using TUnit.Core;
using TUnit.Core.Enums;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

public class DockerSandboxTests
{
	private static readonly IReadOnlyDictionary<string, string?> Env = new Dictionary<string, string?> { ["TOKEN"] = "s3cret-value", ["GONE"] = null };

	[Test]
	public void The_command_mounts_the_workspace_at_the_same_path_and_runs_the_agent_in_the_image()
	{
		var wrapped = new DockerSandbox("img:1", [], null).Wrap("claude", ["-p", "hi"], "/w/trial", Env);

		wrapped.FileName.Should().Be("docker");
		wrapped.Arguments.Take(3).Should().Equal("run", "--rm", "--init");
		wrapped.Arguments.Should().ContainInOrder("-v", "/w/trial:/w/trial", "-w", "/w/trial");
		wrapped.Arguments.Skip(wrapped.Arguments.ToList().IndexOf("img:1")).Should().Equal("img:1", "claude", "-p", "hi");
	}

	[Test]
	public void A_value_never_reaches_the_command_line_only_the_name_does_and_the_value_is_set_for_the_docker_client()
	{
		var wrapped = new DockerSandbox("img", ["HOST_KEY"], null).Wrap("claude", [], "/w", Env);

		wrapped.Arguments.Should().NotContain(a => a.Contains("s3cret-value", StringComparison.Ordinal));
		wrapped.Arguments.Should().ContainInOrder("-e", "TOKEN").And.ContainInOrder("-e", "HOST_KEY");
		wrapped.Arguments.Should().NotContain("GONE");
		wrapped.Environment["TOKEN"].Should().Be("s3cret-value");
		wrapped.Environment.Should().NotContainKey("HOST_KEY");
	}

	[Test]
	public void A_name_the_trial_already_sets_is_passed_once()
	{
		var wrapped = new DockerSandbox("img", ["TOKEN"], null).Wrap("claude", [], "/w", Env);

		wrapped.Arguments.Count(a => a == "TOKEN").Should().Be(1);
	}

	[Test]
	public void A_network_mode_is_passed_and_the_default_adds_nothing()
	{
		new DockerSandbox("img", [], "none").Wrap("c", [], "/w", Env).Arguments.Should().ContainInOrder("--network", "none");
		new DockerSandbox("img", [], null).Wrap("c", [], "/w", Env).Arguments.Should().NotContain("--network");
	}

	[Test]
	public void Cleanup_kills_the_container_that_was_named_and_each_run_gets_its_own_name()
	{
		var sandbox = new DockerSandbox("img", [], null);
		var a = sandbox.Wrap("c", [], "/w", Env);
		var b = sandbox.Wrap("c", [], "/w", Env);

		var name = a.Arguments[a.Arguments.ToList().IndexOf("--name") + 1];
		a.CleanupArguments.Should().Equal("kill", name);
		name.Should().StartWith("silk-");
		b.Arguments[b.Arguments.ToList().IndexOf("--name") + 1].Should().NotBe(name);
	}

	[Test]
	public void The_suite_reads_a_docker_sandbox_and_local_means_none()
	{
		var docker = SuiteLoader.Parse(
			"name: s\nenvironment:\n  sandbox:\n    docker:\n      image: ghcr.io/x/agents:1\n      env: [ANTHROPIC_API_KEY]\n      network: none\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c"
		);
		var local = SuiteLoader.Parse("name: s\nenvironment:\n  sandbox: local\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c");

		docker.Docker!.Image.Should().Be("ghcr.io/x/agents:1");
		docker.Docker.Env.Should().Equal("ANTHROPIC_API_KEY");
		docker.Docker.Network.Should().Be("none");
		local.Docker.Should().BeNull();
	}

	[Test]
	[Arguments("environment:\n  sandbox: vm", "use local")]
	[Arguments("environment:\n  sandbox:\n    docker:\n      env: [A]", "needs an image")]
	[Arguments("environment:\n  sandbox:\n    docker:\n      image: i\n      env: [\"KEY=value\"]", "names only")]
	[Arguments("environment:\n  sandbox:\n    podman: {image: i}", "needs a docker map")]
	public void A_bad_sandbox_is_refused_with_a_reason(string environment, string message) =>
		((Action)(() => SuiteLoader.Parse($"name: s\n{environment}\nscenarios:\n  - id: a\n    prompt: p\n    success_criteria: c")))
			.Should()
			.Throw<FormatException>()
			.WithMessage($"*{message}*");

	[Test]
	public async Task The_trial_runner_gives_the_agent_a_docker_sandbox_built_from_the_suite()
	{
		var scenario = Scenario();
		var agent = new FakeAgent(_ => Run([]));
		var suite = Suite(scenario) with { Docker = new DockerSpec("img", ["K"], "none") };

		await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null, "fake-docker").RunAsync(
			suite,
			Path.GetTempPath(),
			scenario,
			CancellationToken.None
		);

		agent.Specs.Single().Sandbox.Should().BeOfType<DockerSandbox>();
	}

	[Test]
	public async Task A_suite_without_a_sandbox_runs_on_the_host()
	{
		var scenario = Scenario();
		var agent = new FakeAgent(_ => Run([]));

		await new TrialRunner(agent, new FakeJudge(true), _ => null, TextWriter.Null).RunAsync(
			Suite(scenario),
			Path.GetTempPath(),
			scenario,
			CancellationToken.None
		);

		agent.Specs.Single().Sandbox.Should().BeNull();
	}

	[Test]
	public async Task An_acp_agent_refuses_a_sandbox_instead_of_running_on_the_host()
	{
		var spec = new TrialSpec("p", Path.GetTempPath(), [], 5, TimeSpan.FromSeconds(5), new Dictionary<string, string>(), null, new DockerSandbox("img", []));

		var transcript = await new AcpRunner("copilot", "copilot-does-not-exist", ["--acp"]).RunAsync(spec, CancellationToken.None);

		transcript.RunFailed.Should().BeTrue();
		transcript.FailureReason.Should().Contain("not supported for the ACP agent 'copilot'");
	}

	private const string FakeDocker =
		"""
		#!/bin/sh
		here=$(dirname "$0")
		printf '%s\n' "$@" >> "$here/docker.log"
		if [ "$1" = "kill" ]; then exit 0; fi
		if [ -f "$here/hang" ]; then sleep 30; fi
		cat "$here/stream.jsonl"
		""";

	private static (DirectoryInfo Fake, string Script) FakeDockerDir(bool hang)
	{
		var fake = Directory.CreateTempSubdirectory("silk-fake-docker-");
		var script = Path.Combine(fake.FullName, "docker");
		File.WriteAllText(script, FakeDocker);
		File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		File.WriteAllText(Path.Combine(fake.FullName, "stream.jsonl"), Fixture("claude/shout.stream.jsonl"));
		if (hang)
			File.WriteAllText(Path.Combine(fake.FullName, "hang"), "");
		return (fake, script);
	}

	[Test]
	[ExcludeOn(OS.Windows)] // the fake docker is a POSIX script
	public async Task A_claude_run_goes_through_docker_run_and_its_output_is_parsed_as_usual()
	{
		var (fake, script) = FakeDockerDir(hang: false);
		try
		{
			var spec = new TrialSpec(
				"say hi",
				"/w/trial",
				[],
				7,
				TimeSpan.FromSeconds(30),
				new Dictionary<string, string> { ["SILK_FAKE_DIR"] = fake.FullName },
				null,
				new DockerSandbox("img:1", [], null, script)
			);

			// the workspace path must exist for the host process's working directory
			Directory.CreateDirectory("/tmp/silk-sandbox-ws");
			var transcript = await new ClaudeRunner().RunAsync(spec with { WorkingDirectory = "/tmp/silk-sandbox-ws" }, CancellationToken.None);

			transcript.RunFailed.Should().BeFalse(transcript.FailureReason);
			transcript.ToolCalls.Select(c => c.Qualified).Should().Contain("echo/shout");
			var log = File.ReadAllLines(Path.Combine(fake.FullName, "docker.log"));
			log.Take(2).Should().Equal("run", "--rm");
			log.Should().ContainInOrder("img:1", "claude", "-p", "say hi");
			log.Should().ContainInOrder("-v", "/tmp/silk-sandbox-ws:/tmp/silk-sandbox-ws");
		}
		finally
		{
			fake.Delete(recursive: true);
			Directory.Delete("/tmp/silk-sandbox-ws", recursive: true);
		}
	}

	[Test]
	[ExcludeOn(OS.Windows)]
	public async Task A_run_that_times_out_has_its_container_killed_by_name()
	{
		var (fake, script) = FakeDockerDir(hang: true);
		try
		{
			var result = await ProcessRunner.RunAsync(
				"claude",
				["-p", "x"],
				Path.GetTempPath(),
				new Dictionary<string, string?> { ["SILK_FAKE_DIR"] = fake.FullName },
				TimeSpan.FromSeconds(1),
				CancellationToken.None,
				new DockerSandbox("img", [], null, script)
			);

			result.TimedOut.Should().BeTrue();
			var log = File.ReadAllLines(Path.Combine(fake.FullName, "docker.log"));
			var name = log[Array.IndexOf(log, "--name") + 1];
			log.Should().ContainInOrder("kill", name);
		}
		finally
		{
			fake.Delete(recursive: true);
		}
	}
}

public class EvalsImportTests
{
	private const string Evals =
		"""
		{
		  "skill_name": "csv-analyzer",
		  "evals": [
		    {
		      "id": 1,
		      "prompt": "Find the \"top\" 3 months\nthen chart them: é ✓",
		      "expected_output": "A bar chart.",
		      "files": ["evals/files/sales_2025.csv"],
		      "assertions": ["The output includes a bar chart image file", "Both axes are labeled"]
		    },
		    { "id": "clean", "prompt": "clean it", "expected_output": "A cleaned CSV." }
		  ]
		}
		""";

	[Test]
	public void An_evals_file_becomes_a_suite_with_two_arms_that_loads_and_keeps_every_character()
	{
		var suite = SuiteLoader.Parse(AgentSkillsEvals.ToSuiteYaml(Evals, "../csv-analyzer"));

		suite.Name.Should().Be("csv-analyzer-evals");
		suite.Arms!["with-skill"].Skills.Should().Equal("../csv-analyzer");
		suite.Arms["without-skill"].Skills.Should().BeEmpty();
		suite.Scenarios.Select(s => s.Id).Should().Equal("eval-1", "eval-clean");
		var first = suite.Scenarios[0];
		first.Prompt.Should().Be("Find the \"top\" 3 months\nthen chart them: é ✓");
		first.SuccessCriteria.Should().Be("A bar chart.");
		first.Rubric.Should().Equal("The output includes a bar chart image file", "Both axes are labeled");
		first
			.Setup
			.Should()
			.ContainSingle()
			.Which
			.Should()
			.Contain("cp -R \"../csv-analyzer/evals/files/sales_2025.csv\" \"$SILK_WORKSPACE/evals/files/sales_2025.csv\"");
		suite.Scenarios[1].Rubric.Should().BeEmpty();
		suite.Scenarios[1].Setup.Should().BeEmpty();
	}

	[Test]
	[Arguments("""{"evals":[{"id":1,"prompt":"p","expected_output":"e"}]}""", "no skill_name")]
	[Arguments("""{"skill_name":"s"}""", "no evals array")]
	[Arguments("""{"skill_name":"s","evals":[]}""", "no evals.")]
	[Arguments("""{"skill_name":"s","evals":[{"prompt":"p","expected_output":"e"}]}""", "has no id")]
	[Arguments("""{"skill_name":"s","evals":[{"id":1,"expected_output":"e"}]}""", "has no prompt")]
	[Arguments("""{"skill_name":"s","evals":[{"id":1,"prompt":"p"}]}""", "neither expected_output nor assertions")]
	[Arguments("""{"skill_name":"s","evals":[{"id":1,"prompt":"p","expected_output":"e"},{"id":1,"prompt":"p","expected_output":"e"}]}""", "duplicate eval id")]
	[Arguments("""{"skill_name":"s","evals":[{"id":1,"prompt":"p","expected_output":"e","files":["../x"]}]}""", "relative path inside the skill folder")]
	[Arguments("""{"skill_name":"s","evals":[{"id":1,"prompt":"p","assertions":[5]}]}""", "")]
	[Arguments("not json", "not valid JSON")]
	public void A_file_that_is_not_an_evals_file_is_refused_naming_the_problem(string json, string message)
	{
		if (message.Length == 0)
		{
			// a number in an assertion is read as its text rather than refused: the format says strings, silk is lenient about scalars
			AgentSkillsEvals.ToSuiteYaml(json, "s").Should().Contain("5");
			return;
		}

		((Action)(() => AgentSkillsEvals.ToSuiteYaml(json, "s"))).Should().Throw<FormatException>().WithMessage($"*{message}*");
	}

	private static (SilkCli Cli, StringWriter Out, StringWriter Err) Cli(string dir)
	{
		var o = new StringWriter();
		var e = new StringWriter();
		return (new SilkCli(o, e, dir, _ => null, _ => null, _ => new FakeJudge(true)), o, e);
	}

	[Test]
	public void The_command_writes_the_suite_next_to_the_evals_and_never_overwrites_it()
	{
		using var dir = new TempDir();
		var skill = Path.Combine(dir.Path, "csv-analyzer");
		Directory.CreateDirectory(Path.Combine(skill, "evals"));
		File.WriteAllText(Path.Combine(skill, "evals", "evals.json"), Evals);
		var (cli, output, error) = Cli(dir.Path);

		cli.ImportEvals("csv-analyzer", null).Should().Be(0);

		var written = Path.Combine(skill, "evals", "csv-analyzer.silk.yaml");
		var suite = SuiteLoader.Load(written);
		suite.Arms!["with-skill"].Skills.Should().Equal("..");
		output.ToString().Should().Contain("silk run");
		File.WriteAllText(written, "mine");
		cli.ImportEvals("csv-analyzer", null).Should().Be(2);
		error.ToString().Should().Contain("not overwriting");
		File.ReadAllText(written).Should().Be("mine");
	}

	[Test]
	public void A_folder_without_evals_exits_two_and_a_broken_file_exits_two_without_writing()
	{
		using var dir = new TempDir();
		Directory.CreateDirectory(Path.Combine(dir.Path, "s", "evals"));
		var (cli, _, error) = Cli(dir.Path);

		cli.ImportEvals("s", null).Should().Be(2);
		error.ToString().Should().Contain("no evals/evals.json");
		File.WriteAllText(Path.Combine(dir.Path, "s", "evals", "evals.json"), "{}");
		cli.ImportEvals("s", null).Should().Be(2);
		Directory.GetFiles(Path.Combine(dir.Path, "s", "evals"), "*.silk.yaml").Should().BeEmpty();
	}
}

public class AgentsCommandTests
{
	[Test]
	public void The_catalog_knows_the_six_agents_their_transport_and_which_have_a_verified_skills_directory()
	{
		AgentRegistry.Catalog.Select(a => a.Name).Should().Equal("claude", "codex", "cursor", "gemini", "copilot", "opencode");
		AgentRegistry.Catalog.Single(a => a.Name == "cursor").Executable.Should().Be("cursor-agent");
		AgentRegistry.Catalog.Where(a => a.Transport == "native").Select(a => a.Name).Should().Equal("claude", "codex", "cursor");
		AgentRegistry.Catalog.Where(a => a.SkillsDirectory is not null).Select(a => a.Name).Should().Equal("claude", "codex", "cursor", "copilot");
	}

	[Test]
	public async Task The_command_prints_each_agent_as_found_with_its_version_or_not_found()
	{
		var output = new StringWriter();
		var cli = new SilkCli(output, new StringWriter(), ".", _ => null, _ => null, _ => new FakeJudge(true));

		await cli.AgentsAsync(AgentRegistry.Catalog, (exe, _) => Task.FromResult<string?>(exe == "codex" ? "codex 9.9" : null), CancellationToken.None);

		var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
		lines.Should().HaveCount(6);
		lines.Single(l => l.StartsWith("codex", StringComparison.Ordinal)).Should().Contain("codex 9.9").And.Contain("native").And.Contain(".agents/skills");
		lines.Single(l => l.StartsWith("gemini", StringComparison.Ordinal)).Should().Contain("not found").And.Contain("acp").And.Contain("unsupported");
	}

	[Test]
	public async Task Probing_an_executable_that_does_not_exist_says_not_installed_instead_of_throwing() =>
		(await AgentRegistry.ProbeVersionAsync("silk-no-such-agent-binary", CancellationToken.None)).Should().BeNull();

	[Test]
	[ExcludeOn(OS.Windows)]
	public async Task An_executable_that_fails_its_version_flag_is_not_reported_as_installed_and_one_that_answers_gives_its_first_line()
	{
		using var dir = new TempDir();
		var bad = Path.Combine(dir.Path, "bad");
		var good = Path.Combine(dir.Path, "good");
		File.WriteAllText(bad, "#!/bin/sh\necho oops\nexit 1\n");
		File.WriteAllText(good, "#!/bin/sh\necho 'good 1.2.3'\necho second\n");
		foreach (var f in new[] { bad, good })
			File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		(await AgentRegistry.ProbeVersionAsync(bad, CancellationToken.None)).Should().BeNull();
		(await AgentRegistry.ProbeVersionAsync(good, CancellationToken.None)).Should().Be("good 1.2.3");
	}
}
