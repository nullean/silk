using Nullean.Silk.Judging;
using Nullean.Silk.Reporting;

namespace Nullean.Silk.Scoring;

/// <summary>
/// Which rubric criteria tell two arms apart. A criterion that passes in every trial of both arms says nothing about the
/// difference between them (the agentskills guidance is to drop such assertions), so it is listed rather than left to inflate both pass rates.
/// </summary>
public static class ArmSignal
{
	/// <summary>The criteria that passed in every judged trial of both arms, as <c>scenario: criterion</c>, in first-seen order.</summary>
	/// <param name="first">The first arm's results.</param>
	/// <param name="second">The second arm's results.</param>
	public static IReadOnlyList<string> PassedInBoth(IReadOnlyList<ScenarioResult> first, IReadOnlyList<ScenarioResult> second)
	{
		var a = Outcomes(first);
		var b = Outcomes(second);
		return [
			.. a.Where(kv => b.TryGetValue(kv.Key, out var other) && kv.Value.All(o => o) && other.All(o => o)).Select(
				kv => $"{kv.Key.Scenario}: {kv.Key.Criterion}"
			),
		];
	}

	/// <summary>Every criterion's per-trial pass flags; a trial the judge did not rule on (no per-criterion verdict) counts as not passing.</summary>
	private static Dictionary<(string Scenario, string Criterion), List<bool>> Outcomes(IReadOnlyList<ScenarioResult> results)
	{
		Dictionary<(string, string), List<bool>> map = [];
		foreach (var r in results)
		{
			foreach (var c in r.Verdict.Criteria ?? [])
			{
				if (!map.TryGetValue((r.ScenarioId, c.Criterion), out var list))
					map[(r.ScenarioId, c.Criterion)] = list = [];
				list.Add(c.Outcome == CriterionOutcome.Pass);
			}
		}

		return map;
	}
}
