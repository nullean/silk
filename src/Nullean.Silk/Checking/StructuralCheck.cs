// Ported from elastic/mcp-elastic-co-tests (src/McpElastic.Agentic/StructuralCheck.cs); see DECISIONS.md.
using System.Text.RegularExpressions;
using Nullean.Silk.Model;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Checking;

/// <summary>
/// Deterministic facts computed directly from the transcript, independent of the judge: did the agent call every tool the
/// scenario requires and none it forbids, stay inside its turn budget, and have every MCP server actually connect. A judge
/// can be wrong or lenient about nuance; these are facts.
/// </summary>
public static class StructuralCheck
{
	/// <summary>The violations of the scenario's checks. Empty means every check held.</summary>
	/// <param name="scenario">The scenario.</param>
	/// <param name="transcript">What the agent did.</param>
	/// <param name="skills">The skill names the suite can give an agent. Needed to recognise a skill the agent read rather than invoked.</param>
	public static IReadOnlyList<string> Violations(Scenario scenario, Transcript transcript, IReadOnlyCollection<string>? skills = null)
	{
		skills ??= [];
		var activated = SkillActivation.Detect(transcript, skills);
		List<string> violations = [];
		foreach (var server in transcript.McpErrors ?? [])
			violations.Add($"MCP server '{server}' did not connect");
		foreach (var check in scenario.Checks)
		{
			switch (check)
			{
				case CalledCheck c when !transcript.Called(c.Tool):
					violations.Add($"never called required tool '{c.Tool}'");
					break;
				case NotCalledCheck n when transcript.Called(n.Tool):
					violations.Add($"called forbidden tool '{n.Tool}'");
					break;
				case ActivatedCheck a when !activated.Contains(a.Skill, StringComparer.Ordinal):
					violations.Add($"never activated required skill '{a.Skill}'");
					break;
				case NotActivatedCheck n when activated.Contains(n.Skill, StringComparer.Ordinal):
					violations.Add($"activated forbidden skill '{n.Skill}'");
					break;
				case MaxCostCheck c:
					if (transcript.Usage?.CostUsd is not { } cost)
						violations.Add($"cannot check max_cost_usd {c.Usd}: the agent did not report a cost");
					else if (cost > c.Usd)
						violations.Add($"cost ${cost:0.0000}, more than the allowed ${c.Usd}");
					break;
				case MaxTokensCheck t:
					if (transcript.Usage is not { InputTokens: not null } || transcript.Usage.OutputTokens is null)
						violations.Add($"cannot check max_tokens {t.Tokens}: the agent did not report its tokens");
					else if (transcript.Usage.InputTokens + transcript.Usage.OutputTokens is var total && total > t.Tokens)
						violations.Add($"used {total} tokens, more than the allowed {t.Tokens}");
					break;
				case AnswerContainsCheck c:
					if (Answer(transcript, "answer_contains", violations) is { } contains && !contains.Contains(c.Value, Comparison(c.CaseSensitive)))
						violations.Add($"the answer does not contain '{c.Value}'");
					break;
				case AnswerContainsAnyCheck c:
					if (Answer(transcript, "answer_contains_any", violations) is { } any && !c.Values.Any(v => any.Contains(v, Comparison(c.CaseSensitive))))
						violations.Add($"the answer contains none of {string.Join(", ", c.Values.Select(v => $"'{v}'"))}");
					break;
				case AnswerMatchesCheck c:
					if (Answer(transcript, "answer_matches", violations) is { } matches && !Matches(matches, c))
						violations.Add($"the answer does not match /{c.Pattern}/");
					break;
				case AnswerLengthCheck c:
					if (Answer(transcript, "answer_length", violations) is { } text)
					{
						if (c.Min is { } min && text.Length < min)
							violations.Add($"the answer is {text.Length} characters, fewer than the required {min}");
						if (c.Max is { } max && text.Length > max)
							violations.Add($"the answer is {text.Length} characters, more than the allowed {max}");
					}

					break;
				case MaxTurnsCheck { } m:
					if (transcript.Usage?.Turns is not { } turns)
						violations.Add($"cannot check max_turns {m.Turns}: the agent did not report its turns");
					else if (turns > m.Turns)
						violations.Add($"took {turns} turns, more than the allowed {m.Turns}");
					break;
			}
		}

		if (scenario.Triggers is { } triggers)
		{
			if (string.Equals(triggers, "none", StringComparison.OrdinalIgnoreCase))
			{
				var unwanted = activated.Where(a => skills.Count == 0 || skills.Contains(a, StringComparer.Ordinal)).ToList();
				if (unwanted.Count > 0)
					violations.Add($"activated {string.Join(", ", unwanted.Select(u => $"'{u}'"))} where no skill was expected");
			}
			else if (!activated.Contains(triggers, StringComparer.Ordinal))
				violations.Add($"never activated the skill '{triggers}' this prompt should trigger");
		}

		return violations;
	}

	/// <summary>The final answer, or null after recording that a check could not be made. A missing answer fails the check instead of passing unchecked.</summary>
	private static string? Answer(Transcript transcript, string check, List<string> violations)
	{
		if (!string.IsNullOrEmpty(transcript.FinalAnswer))
			return transcript.FinalAnswer;
		violations.Add($"cannot check {check}: the agent gave no final answer");
		return null;
	}

	private static StringComparison Comparison(bool caseSensitive) => caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

	private static bool Matches(string answer, AnswerMatchesCheck check)
	{
		var options = check.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
		try
		{
			// A bounded wait: a pathological pattern fails the check instead of hanging the run.
			return Regex.IsMatch(answer, check.Pattern, options, TimeSpan.FromSeconds(2));
		}
		catch (RegexMatchTimeoutException)
		{
			return false;
		}
	}
}
