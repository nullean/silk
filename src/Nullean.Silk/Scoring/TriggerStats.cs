namespace Nullean.Silk.Scoring;

/// <summary>How reliably skills activate when they should, and stay quiet when they should not.</summary>
/// <param name="ExpectedTrials">Trials of prompts that should activate a skill.</param>
/// <param name="Triggered">Of those, the trials that did.</param>
/// <param name="QuietTrials">Trials of prompts that should activate no skill (<c>triggers: none</c>).</param>
/// <param name="FalseTriggers">Of those, the trials that activated one anyway.</param>
public sealed record TriggerStats(int ExpectedTrials, int Triggered, int QuietTrials, int FalseTriggers)
{
	/// <summary>The share of should-trigger trials that triggered; null when there were none.</summary>
	public double? TriggerRate => ExpectedTrials == 0 ? null : (double)Triggered / ExpectedTrials;

	/// <summary>The share of should-not-trigger trials that triggered a skill; null when there were none.</summary>
	public double? FalseTriggerRate => QuietTrials == 0 ? null : (double)FalseTriggers / QuietTrials;
}
