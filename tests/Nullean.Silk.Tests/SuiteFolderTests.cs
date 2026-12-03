using AwesomeAssertions;
using Nullean.Silk.Cli;
using Nullean.Silk.Model;
using Nullean.Silk.Running;
using Nullean.Silk.Transcripts;
using static Nullean.Silk.Tests.Samples;

namespace Nullean.Silk.Tests;

/// <summary>A suite given as a folder: suite.yaml for the settings, one file per scenario, the id from the file's name.</summary>
public class SuiteFolderTests
{
	private const string Scenario = "prompt: p\nsuccess_criteria: c\n";

	private static string Write(TempDir dir, string relative, string content)
	{
		var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir.Path, relative)); // separators as the loader reports them, on Windows too
		Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
		return path;
	}

	private static string Message(string folder) => ((Action)(() => SuiteLoader.Load(folder))).Should().Throw<FormatException>().Which.Message;

	[Test]
	public void A_folder_loads_its_settings_from_suite_yaml_and_one_scenario_per_file_with_the_id_from_the_file_name()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "name: my-mcp\nmax_turns: 5\nenvironment:\n  mcp:\n    local: {type: stdio, command: ./server.sh}\n");
		var file = Write(dir, "esql-count.yaml", Scenario + "checks:\n  - called: local/count\n");

		var suite = SuiteLoader.Load(dir.Path);

		suite.Name.Should().Be("my-mcp");
		suite.MaxTurns.Should().Be(5);
		suite.Mcp.Should().ContainSingle().Which.Name.Should().Be("local");
		var scenario = suite.Scenarios.Should().ContainSingle().Which;
		scenario.Id.Should().Be("esql-count");
		scenario.Checks.Should().Equal(new CalledCheck("local/count"));
		scenario.File.Should().Be(file);
	}

	[Test]
	public void Scenarios_come_from_the_folder_and_its_scenarios_folder_in_file_name_order_after_the_inline_ones()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "name: s\nscenarios:\n  - {id: inline, prompt: p, success_criteria: c}\n");
		Write(dir, "b.yaml", Scenario);
		Write(dir, "a.yml", Scenario);
		Write(dir, "scenarios/z.yaml", Scenario);
		Write(dir, "scenarios/m.yaml", Scenario);
		Write(dir, "notes.txt", "not a scenario");
		Write(dir, "scenarios/deeper/ignored.yaml", Scenario);

		var suite = SuiteLoader.Load(dir.Path);

		suite.Scenarios.Select(s => s.Id).Should().Equal("inline", "a", "b", "m", "z");
		suite.Scenarios[0].File.Should().Be(System.IO.Path.Combine(dir.Path, "suite.yaml"));
	}

	[Test]
	public void A_folder_without_suite_yaml_is_named_after_the_folder_and_has_no_servers()
	{
		using var dir = new TempDir();
		Write(dir, "only.yaml", Scenario);

		var suite = SuiteLoader.Load(dir.Path + "/");

		suite.Name.Should().Be(System.IO.Path.GetFileName(dir.Path));
		suite.Mcp.Should().BeEmpty();
		suite.Scenarios.Should().ContainSingle().Which.Id.Should().Be("only");
	}

	[Test]
	public void A_suite_yaml_without_a_name_takes_the_folder_name()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "trials: 3\n");
		Write(dir, "a.yaml", Scenario);

		var suite = SuiteLoader.Load(dir.Path);

		suite.Name.Should().Be(System.IO.Path.GetFileName(dir.Path));
		suite.Trials.Should().Be(3);
	}

	[Test]
	public void A_scenario_file_with_an_id_key_is_an_error_naming_the_file()
	{
		using var dir = new TempDir();
		var file = Write(dir, "a.yaml", "id: other\n" + Scenario);

		Message(dir.Path).Should().StartWith(file).And.Contain("takes its id from the file name");
	}

	[Test]
	public void The_same_file_name_in_the_folder_and_in_scenarios_is_a_duplicate_naming_both_files()
	{
		using var dir = new TempDir();
		var a = Write(dir, "same.yaml", Scenario);
		var b = Write(dir, "scenarios/same.yaml", Scenario);

		Message(dir.Path).Should().Contain("duplicate scenario id 'same'").And.Contain(a).And.Contain(b);
	}

	[Test]
	public void A_folder_with_no_scenarios_is_an_error()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "name: s\n");

		Message(dir.Path).Should().Contain("needs scenarios");
	}

	[Test]
	public void A_suite_file_inside_a_folder_is_an_error_not_a_scenario()
	{
		using var dir = new TempDir();
		var file = Write(dir, "other.silk.yaml", "name: x\nscenarios: []\n");

		Message(dir.Path).Should().StartWith(file).And.Contain("that is a suite file");
	}

	[Test]
	public void Both_suite_yaml_and_suite_yml_is_an_error()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "name: s\n");
		Write(dir, "suite.yml", "name: s\n");
		Write(dir, "a.yaml", Scenario);

		Message(dir.Path).Should().Contain("both suite.yaml and suite.yml");
	}

	[Test]
	public void A_scenario_file_that_is_a_list_or_is_missing_a_prompt_names_the_file()
	{
		using var dir = new TempDir();
		var list = Write(dir, "a.yaml", "- one\n- two\n");
		Message(dir.Path).Should().StartWith(list);
		File.Delete(list);

		var noPrompt = Write(dir, "b.yaml", "success_criteria: c\n");
		Message(dir.Path).Should().StartWith(noPrompt).And.Contain("needs a prompt");
	}

	[Test]
	public async Task The_cli_runs_a_folder_with_the_folder_as_the_base_for_hooks_and_lists_its_scenarios()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "name: folder-suite\nenvironment:\n  hooks:\n    setup: [echo hi > ran.txt]\n");
		Write(dir, "one.yaml", Scenario);
		Write(dir, "scenarios/two.yaml", Scenario);
		StringWriter output = new(), error = new();

		SilkCli Cli() =>
			new(output, error, dir.Path, _ => null, n => n == "fake" ? new FakeAgent(_ => Run([Call("shout", "echo")])) : null, _ => new FakeJudge(true));

		Cli().List(dir.Path).Should().Be(0, error.ToString());
		output.ToString().Should().Contain("one").And.Contain("two");

		var code = await Cli().RunAsync(
			dir.Path,
			"fake",
			null,
			System.IO.Path.Combine(dir.Path, "out"),
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None
		);

		code.Should().Be(0, error.ToString());
		output.ToString().Should().Contain("2/2 passed");
		File.Exists(System.IO.Path.Combine(dir.Path, "ran.txt")).Should().BeTrue("hooks run in the suite folder, not its parent");
	}

	[Test]
	public async Task A_failed_scenario_is_annotated_on_its_own_file_and_an_inline_one_on_suite_yaml()
	{
		using var dir = new TempDir();
		Write(dir, "suite.yaml", "name: s\nscenarios:\n  - {id: inline, prompt: p, success_criteria: c}\n");
		Write(dir, "scenarios/own.yaml", Scenario);
		StringWriter output = new(), error = new();

		string? Environment(string n) => n switch
		{
			"GITHUB_ACTIONS" => "true",
			"GITHUB_WORKSPACE" => dir.Path,
			_ => null
		};

		var cli = new SilkCli(output, error, dir.Path, Environment, n => n == "fake" ? new FakeAgent(_ => Run([])) : null, _ => new FakeJudge(false));
		var code = await cli.RunAsync(
			dir.Path,
			"fake",
			null,
			System.IO.Path.Combine(dir.Path, "out"),
			new JudgeChoice("cli", null, null),
			null,
			CancellationToken.None
		);

		code.Should().Be(1);
		var lines = output.ToString().Split('\n');
		lines.Should().Contain(l => l.StartsWith("::error file=scenarios/own.yaml,") && l.Contains("own"));
		lines.Should().Contain(l => l.StartsWith("::error file=suite.yaml,") && l.Contains("inline"));
	}
}
