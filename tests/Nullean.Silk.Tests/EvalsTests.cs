using System.Text.RegularExpressions;
using AwesomeAssertions;
using Nullean.Silk.Baselines;
using Nullean.Silk.Model;

namespace Nullean.Silk.Tests;

/// <summary>The suites silk runs on itself (evals/), checked without an agent: they load, and the workflow runs every one of them.</summary>
public partial class EvalsTests
{
	private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));

	private static string[] Folders =>
		[
			.. Directory
				.GetDirectories(Path.Combine(Root, "evals"))
				.Select(d => Path.GetFileName(d)!)
				.Where(n => n != "skills")
				.OrderBy(n => n, StringComparer.Ordinal)
		];

	[Test]
	public void There_is_a_suite_for_every_axis_silk_can_measure()
	{
		Folders.Should().Equal("contest", "cost", "handling", "outcome", "reliability", "safety", "trigger", "uplift");
	}

	[Test]
	public void Every_suite_loads_under_its_own_name_with_scenarios()
	{
		foreach (var folder in Folders)
		{
			var suite = SuiteLoader.Load(Path.Combine(Root, "evals", folder));
			suite.Name.Should().Be(folder);
			suite.Scenarios.Should().NotBeEmpty(folder);
		}
	}

	[Test]
	public void Every_suite_has_an_accepted_baseline_that_loads_names_only_its_scenarios_and_covers_all_of_them()
	{
		foreach (var folder in Folders)
		{
			var path = Path.Combine(Root, "evals", folder);
			var suite = SuiteLoader.Load(path);
			var baseline = BaselineStore.FolderFor(path);
			BaselineStore.IsBaseline(baseline).Should().BeTrue($"{folder} has no accepted baseline: run the suite, then silk accept {folder}");
			var accepted = BaselineStore.Read(baseline, _ => null);
			var ids = suite.Scenarios.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
			accepted
				.Keys
				.Select(k => k.Scenario)
				.Distinct()
				.Should()
				.BeEquivalentTo(
					ids,
					$"{folder}'s baseline must cover exactly the suite's scenarios (a new one needs silk accept, a removed one an accept of its orphan)"
				);
			BaselineStore.Compare(accepted, accepted, ids).Should().OnlyContain(st => st.State == BaselineStore.State.Unchanged);
		}
	}

	[Test]
	public void Every_skill_a_suite_names_exists()
	{
		foreach (var folder in Folders)
		{
			var suite = SuiteLoader.Load(Path.Combine(Root, "evals", folder));
			foreach (var skill in suite.Skills.Concat(suite.Arms.SelectMany(a => a.Value.Skills)))
				File.Exists(Path.Combine(Root, "evals", folder, skill, "SKILL.md")).Should().BeTrue($"{folder} names {skill}");
		}
	}

	[Test]
	public void The_workflow_runs_every_suite_and_only_those()
	{
		var workflow = File.ReadAllText(Path.Combine(Root, ".github/workflows/dogfood.yml"));
		Matrix().Matches(workflow).Select(m => m.Groups[1].Value).OrderBy(n => n, StringComparer.Ordinal).Should().Equal(Folders);
	}

	[GeneratedRegex(@"- \{suite: (\w+), baseline: (?:true|false), arms: (?:true|false)\}")]
	private static partial Regex Matrix();
}
