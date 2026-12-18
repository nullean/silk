using System.Globalization;
using System.Text;
using Nullean.Silk.Checking;
using Nullean.Silk.Scoring;

namespace Nullean.Silk.Reporting;

/// <summary>
/// The pass rate of an arm's trials split by whether the agent loaded one of the arm's skills. A skill can load every time and change
/// nothing, or help only when it loads; this says which. It is not a controlled comparison: the trials where the skill loaded are not a
/// random half, so a difference here is a lead to follow, and the two-arm comparison is the evidence of uplift.
/// </summary>
/// <param name="LoadedTrials">Trials in which the agent activated one of the skills.</param>
/// <param name="LoadedPasses">Of those, how many passed.</param>
/// <param name="QuietTrials">Trials in which it activated none.</param>
/// <param name="QuietPasses">Of those, how many passed.</param>
public sealed record UpliftByActivation(int LoadedTrials, int LoadedPasses, int QuietTrials, int QuietPasses)
{
	/// <summary>Splits an arm's results by activation of any of <paramref name="skills"/>; null when the arm has no skills.</summary>
	/// <param name="results">Every trial of the arm.</param>
	/// <param name="skills">The skill names the arm gave the agent.</param>
	public static UpliftByActivation? Compute(IReadOnlyList<ScenarioResult> results, IReadOnlyCollection<string> skills)
	{
		if (skills.Count == 0 || results.Count == 0)
			return null;
		int loaded = 0, loadedPasses = 0, quiet = 0, quietPasses = 0;
		foreach (var result in results)
		{
			var activated = SkillActivation.Detect(result.Transcript, skills).Any(skills.Contains);
			if (activated)
			{
				loaded++;
				if (result.Pass)
					loadedPasses++;
			}
			else
			{
				quiet++;
				if (result.Pass)
					quietPasses++;
			}
		}

		return new UpliftByActivation(loaded, loadedPasses, quiet, quietPasses);
	}

	/// <summary>The split as text.</summary>
	public string Render()
	{
		var sb = new StringBuilder();
		sb.AppendLine("pass rate by whether the skill loaded (trials where it did are not a random half, so this is a lead, not proof):");
		sb.AppendLine(CultureInfo.InvariantCulture, $"  {"skill loaded",-18}{Cell(LoadedTrials, LoadedPasses)}");
		sb.AppendLine(CultureInfo.InvariantCulture, $"  {"skill not loaded",-18}{Cell(QuietTrials, QuietPasses)}");
		if (LoadedTrials == 0)
			sb.AppendLine("  the skill never loaded, so it cannot have helped: look at its description (silk triggers).");
		else if (QuietTrials == 0)
			sb.AppendLine("  the skill loaded in every trial, so there is nothing to split by: the comparison with an arm without it is the evidence.");
		else if (LoadedTrials > 0 && QuietTrials > 0)
		{
			var delta = ((double)LoadedPasses / LoadedTrials) - ((double)QuietPasses / QuietTrials);
			sb.AppendLine(CultureInfo.InvariantCulture, $"  loaded minus not loaded: {delta:+0%;-0%;0%}");
		}

		return sb.ToString();
	}

	private static string Cell(int trials, int passes)
	{
		if (trials == 0)
			return "no trials";
		var (low, high) = Statistics.Wilson(passes, trials);
		return string.Create(CultureInfo.InvariantCulture, $"{(double)passes / trials:0%} ({passes}/{trials}; 95% between {low:0%} and {high:0%})");
	}
}
