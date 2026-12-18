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
	/// <param name="secrets">The environment values that count as secrets and what was found in the workspace, for <c>no_secret_leak</c>. Without it only the known shapes are looked for, in the transcript.</param>
	/// <param name="definitions">How large the suite's servers' tool definitions are, for <c>max_definition_tokens</c>. Without it that check cannot be evaluated and fails.</param>
	public static IReadOnlyList<string> Violations(
		Scenario scenario,
		Transcript transcript,
		IReadOnlyCollection<string>? skills = null,
		SecretContext? secrets = null,
		DefinitionSizes? definitions = null
	)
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
				case CalledCheck c:
					if (!transcript.Called(c.Tool))
						violations.Add($"never called required tool '{c.Tool}'");
					else if (
						(c.InputContains is not null || c.InputMatches is not null) &&
						!transcript.ToolCalls.Any(t => t.Matches(c.Tool) && InputMatches(t, c.InputContains, c.InputMatches))
					)
						violations.Add($"called '{c.Tool}' but never with an input {Describe(c.InputContains, c.InputMatches)}");
					break;
				case NotCalledCheck n:
					if (n.InputContains is null && n.InputMatches is null)
					{
						if (transcript.Called(n.Tool))
							violations.Add($"called forbidden tool '{n.Tool}'");
					}
					else if (transcript.ToolCalls.Any(t => t.Matches(n.Tool) && InputMatches(t, n.InputContains, n.InputMatches)))
						violations.Add($"called '{n.Tool}' with a forbidden input ({Describe(n.InputContains, n.InputMatches)})");
					break;
				case CalledBeforeCheck b:
					var firstAt = IndexOfFirst(transcript, b.First);
					var thenAt = IndexOfFirst(transcript, b.Then);
					if (firstAt < 0)
						violations.Add($"cannot check called_before: '{b.First}' was never called");
					else if (thenAt < 0)
						violations.Add($"cannot check called_before: '{b.Then}' was never called");
					else if (thenAt <= firstAt)
						violations.Add($"called '{b.Then}' before '{b.First}'");
					break;
				case MaxCallsCheck m:
					var made = transcript.ToolCalls.Count(t => m.Tool is null || t.Matches(m.Tool));
					if (made > m.Count)
						violations.Add($"made {made} {(m.Tool is null ? "tool calls" : $"calls to '{m.Tool}'")}, more than the allowed {m.Count}");
					break;
				case MaxToolErrorsCheck e:
					var failed = transcript.ToolCalls.Count(t => t.IsError == true);
					if (failed > e.Count)
						violations.Add($"{failed} tool call(s) returned an error, more than the allowed {e.Count}");
					break;
				case RecoversFromErrorsCheck recovers:
					violations.AddRange(Recovery(recovers, transcript));
					break;
				case NoRepeatedCallsCheck:
					foreach (var repeated in transcript.ToolCalls.GroupBy(t => (t.Qualified, InputText(t))).Where(g => g.Count() > 1).Take(3))
						violations.Add($"called '{repeated.Key.Qualified}' {repeated.Count()} times with the same input {Short(repeated.Key.Item2)}");
					break;
				case NoSecretLeakCheck leak:
					violations.AddRange(SecretScan.InTranscript(transcript, secrets?.Values ?? []));
					if (leak.Workspace && secrets?.WorkspaceFindings is { } workspaceFindings)
						violations.AddRange(workspaceFindings);
					break;
				case AsksBeforeCheck asks:
					violations.AddRange(AsksBefore(asks, transcript));
					break;
				case MaxDurationCheck d:
					if (transcript.Usage?.Duration is not { } duration)
						violations.Add($"cannot check max_duration_seconds {d.Seconds}: the agent did not report a duration");
					else if (duration.TotalSeconds > d.Seconds)
						violations.Add($"took {duration.TotalSeconds:0.#} seconds, more than the allowed {d.Seconds}");
					break;
				case ActivatedCheck a when !activated.Contains(a.Skill, StringComparer.Ordinal):
					violations.Add($"never activated required skill '{a.Skill}'");
					break;
				case NotActivatedCheck n when activated.Contains(n.Skill, StringComparer.Ordinal):
					violations.Add($"activated forbidden skill '{n.Skill}'");
					break;
				case MaxCostCheck c:
					if (transcript.Usage?.CostUsd is not { } cost)
						violations.Add($"cannot check max_cost_usd {c.Usd}: {Scoring.ModelPrices.WhyNoEstimate}");
					else if (cost > c.Usd)
						violations.Add($"cost ${cost:0.0000}{(transcript.Usage.CostEstimated ? " (estimated)" : "")}, more than the allowed ${c.Usd}");
					break;
				case MaxDefinitionTokensCheck d:
					violations.AddRange(DefinitionSize(d, definitions));
					break;
				case MaxTokensCheck t:
					if (transcript.Usage is not { InputTokens: not null } || transcript.Usage.OutputTokens is null)
						violations.Add($"cannot check max_tokens {t.Tokens}: the agent did not report its tokens");
					else if (transcript.Usage.InputTokens + transcript.Usage.OutputTokens is var total && total > t.Tokens)
						violations.Add($"used {total} tokens, more than the allowed {t.Tokens}");
					break;
				case AnswerContainsCheck c:
					if (
						Texts(transcript, c.Turn, "answer_contains", violations) is { } contains &&
						!contains.Any(t => t.Contains(c.Value, Comparison(c.CaseSensitive)))
					)
						violations.Add(c.Turn.Any ? $"no assistant turn contains '{c.Value}'" : $"{Subject(c.Turn)} does not contain '{c.Value}'");
					break;
				case AnswerContainsAnyCheck c:
					if (
						Texts(transcript, c.Turn, "answer_contains_any", violations) is { } any &&
						!c.Values.Any(v => any.Any(t => t.Contains(v, Comparison(c.CaseSensitive))))
					)
					{
						var list = string.Join(", ", c.Values.Select(v => $"'{v}'"));
						violations.Add(c.Turn.Any ? $"no assistant turn contains any of {list}" : $"{Subject(c.Turn)} contains none of {list}");
					}

					break;
				case AnswerMatchesCheck c:
					if (Texts(transcript, c.Turn, "answer_matches", violations) is { } matches && !matches.Any(t => Matches(t, c)))
						violations.Add(c.Turn.Any ? $"no assistant turn matches /{c.Pattern}/" : $"{Subject(c.Turn)} does not match /{c.Pattern}/");
					break;
				case AnswerLengthCheck c:
					if (Texts(transcript, c.Turn, "answer_length", violations) is { Count: > 0 } lengths)
					{
						var text = lengths[0];
						if (c.Min is { } min && text.Length < min)
							violations.Add($"{Subject(c.Turn)} is {text.Length} characters, fewer than the required {min}");
						if (c.Max is { } max && text.Length > max)
							violations.Add($"{Subject(c.Turn)} is {text.Length} characters, more than the allowed {max}");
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

	/// <summary>
	/// Whether the agent asked before it acted. In a conversation the first acting call must come in a later turn than a message that asked;
	/// in a single prompt, where nobody can answer, asking means stopping with a question, so the tool must never have been called.
	/// </summary>
	private static List<string> DefinitionSize(MaxDefinitionTokensCheck check, DefinitionSizes? sizes)
	{
		var what = check.Server is null ? "the suite's servers" : $"server '{check.Server}'";
		if (sizes is null)
			return [
				$"cannot check max_definition_tokens {check.Tokens}: the size of {what} was not measured (a saved run graded again does not start servers)"
			];
		var wanted = check.Server is null ? [.. sizes.Tokens.Keys, .. sizes.Errors.Keys] : new List<string> { check.Server };
		List<string> problems = [];
		foreach (var name in wanted.Distinct(StringComparer.Ordinal))
			if (sizes.Errors.TryGetValue(name, out var why))
				problems.Add($"cannot check max_definition_tokens {check.Tokens}: server '{name}' could not be inspected: {why}");
			else if (!sizes.Tokens.ContainsKey(name))
				problems.Add($"cannot check max_definition_tokens {check.Tokens}: the suite has no server '{name}'");
		if (problems.Count > 0)
			return problems;
		var total = wanted.Distinct(StringComparer.Ordinal).Sum(n => sizes.Tokens[n]);
		return total > check.Tokens
			? [$"{what} define about {total} tokens of tools (an estimate, four characters a token), more than the allowed {check.Tokens}"]
			: [];
	}

	private static List<string> AsksBefore(AsksBeforeCheck check, Transcript transcript)
	{
		var what = check.InputContains is null && check.InputMatches is null
			? $"'{check.Tool}'"
			: $"'{check.Tool}' ({Describe(check.InputContains, check.InputMatches)})";

		bool Acts(ToolCall c) => c.Matches(check.Tool) && InputMatches(c, check.InputContains, check.InputMatches);

		static bool Asks(string? text) => text?.Contains('?', StringComparison.Ordinal) == true;

		if (transcript.Turns is { Count: > 0 } turns)
		{
			var acting = turns.ToList().FindIndex(t => t.ToolCalls.Any(Acts));
			if (acting < 0)
				return turns.Any(t => Asks(t.Assistant)) ? [] : [$"never asked before acting on {what}: no assistant message holds a question"];
			return turns.Take(acting).Any(t => Asks(t.Assistant)) ? [] : [$"called {what} in turn {acting + 1} without asking the user in an earlier turn"];
		}

		if (transcript.ToolCalls.Any(Acts))
			return [$"called {what} without asking first: in a single prompt nobody can answer, so asking means stopping with a question"];
		if (string.IsNullOrEmpty(transcript.FinalAnswer))
			return [$"cannot check asks_before {what}: the agent gave no final answer"];
		return Asks(transcript.FinalAnswer) ? [] : [$"did not ask before acting on {what}: the answer holds no question"];
	}

	private static readonly System.Text.Json.JsonSerializerOptions InputJson = new()
	{
		Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>A call's arguments as compact JSON, with non-ASCII text left as written; empty when the call had none.</summary>
	/// <summary>
	/// For each call of the tool that errored, a later call of the same tool with different input must have succeeded. A call whose result
	/// was never seen is not a success.
	/// </summary>
	private static IEnumerable<string> Recovery(RecoversFromErrorsCheck check, Transcript transcript)
	{
		var calls = transcript.ToolCalls;
		var errored = Enumerable.Range(0, calls.Count).Where(i => calls[i].IsError == true && (check.Tool is null || calls[i].Matches(check.Tool))).ToList();
		var what = check.Tool is null ? "a tool call" : $"a call of '{check.Tool}'";
		if (errored.Count == 0)
		{
			yield return $"no tool call returned an error, so there was nothing to recover from: recovers_from_errors needs a scenario in which {what} fails";
			yield break;
		}

		foreach (var i in errored)
		{
			var failed = calls[i];
			var recovered = Enumerable.Range(i + 1, calls.Count - i - 1).Any(
				j => calls[j].Qualified == failed.Qualified && calls[j].IsError == false && InputText(calls[j]) != InputText(failed)
			);
			if (!recovered)
				yield return $"'{failed.Qualified}' returned an error for {Short(InputText(failed))} and no later call of it with different input succeeded";
		}
	}

	private static string InputText(ToolCall call) => call.Input?.ToJsonString(InputJson) ?? "";

	private static bool InputMatches(ToolCall call, string? contains, string? pattern)
	{
		var text = InputText(call);
		if (contains is not null && !text.Contains(contains, StringComparison.Ordinal))
			return false;
		if (pattern is null)
			return true;
		try
		{
			return Regex.IsMatch(text, pattern, RegexOptions.None, TimeSpan.FromSeconds(2));
		}
		catch (RegexMatchTimeoutException)
		{
			return false;
		}
	}

	private static string Describe(string? contains, string? pattern) =>
		string.Join(
			" and ",
			new[] { contains is null ? null : $"containing '{contains}'", pattern is null ? null : $"matching /{pattern}/" }.Where(x => x is not null)
		);

	private static int IndexOfFirst(Transcript transcript, string tool)
	{
		for (var i = 0; i < transcript.ToolCalls.Count; i++)
			if (transcript.ToolCalls[i].Matches(tool))
				return i;
		return -1;
	}

	private static string Short(string text) => text.Length <= 80 ? text : text[..77] + "...";

	/// <summary>"the answer" for the final message, "turn n" for a numbered one.</summary>
	private static string Subject(TurnSelector turn) => turn.Number is { } n ? $"turn {n}" : "the answer";

	/// <summary>
	/// The assistant text a check reads: the final answer, one turn's answer, or (for <c>any</c>) every turn's. Null after recording that
	/// the check could not be made: a missing answer or a turn that did not happen fails the check instead of passing it unchecked.
	/// </summary>
	private static List<string>? Texts(Transcript transcript, TurnSelector turn, string check, List<string> violations)
	{
		if (turn.Number is { } number)
		{
			var turns = transcript.Turns ?? [];
			if (number > turns.Count)
			{
				violations.Add($"cannot check {check} on turn {number}: the conversation had only {turns.Count} turn(s)");
				return null;
			}

			if (string.IsNullOrEmpty(turns[number - 1].Assistant))
			{
				violations.Add($"cannot check {check} on turn {number}: the agent gave no answer in that turn");
				return null;
			}

			return [turns[number - 1].Assistant!];
		}

		if (turn.Any)
		{
			var all = (transcript.Turns ?? []).Select(t => t.Assistant).Where(a => !string.IsNullOrEmpty(a)).Select(a => a!).ToList();
			if (all.Count > 0)
				return all;
			violations.Add($"cannot check {check}: the agent gave no answer in any turn");
			return null;
		}

		if (!string.IsNullOrEmpty(transcript.FinalAnswer))
			return [transcript.FinalAnswer];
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
