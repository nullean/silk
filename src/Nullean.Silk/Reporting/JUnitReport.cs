using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Nullean.Silk.Reporting;

/// <summary>One suite's results as a JUnit <c>testsuite</c>.</summary>
/// <param name="Name">The suite's name.</param>
/// <param name="Agent">The agent that ran.</param>
/// <param name="Arm">The arm, when the suite has arms; each arm becomes its own testsuite.</param>
/// <param name="Results">Every trial's result.</param>
public sealed record JUnitSuite(string Name, string Agent, string? Arm, IReadOnlyList<ScenarioResult> Results);

/// <summary>
/// Renders results as JUnit XML, which GitHub, GitLab, Jenkins and most CI test reporters read. A scenario is a test case. A failed
/// check, outcome command or rubric criterion (an <c>unknown</c> ruling included) is a <c>failure</c>; a run that produced no answer is an
/// <c>error</c>. With several trials each trial is its own test case, named <c>id (trial n)</c>.
/// </summary>
public static class JUnitReport
{
	/// <summary>The XML for one or more suites.</summary>
	/// <param name="suites">The suites, one per arm of a run (or one).</param>
	public static string Render(IReadOnlyList<JUnitSuite> suites)
	{
		var root = new XElement("testsuites");
		var total = 0;
		var failures = 0;
		var errors = 0;
		var time = 0.0;
		foreach (var suite in suites)
		{
			var element = Suite(suite, out var count, out var failed, out var errored, out var seconds);
			root.Add(element);
			total += count;
			failures += failed;
			errors += errored;
			time += seconds;
		}

		root.SetAttributeValue(
			"name",
			Clean(suites.Count == 1 ? suites[0].Name : string.Join(" + ", suites.Select(s => s.Name).Distinct(StringComparer.Ordinal)))
		);
		root.SetAttributeValue("tests", Number(total));
		root.SetAttributeValue("failures", Number(failures));
		root.SetAttributeValue("errors", Number(errors));
		root.SetAttributeValue("time", Seconds(time));
		return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root + "\n";
	}

	private static XElement Suite(JUnitSuite suite, out int count, out int failed, out int errored, out double seconds)
	{
		var repeated = suite.Results.Any(r => r.Trial > 1);
		var element = new XElement("testsuite");
		element.SetAttributeValue("name", Clean(suite.Arm is null ? suite.Name : $"{suite.Name} [{suite.Arm}]"));
		element.Add(
			new XElement(
				"properties",
				new XElement("property", new XAttribute("name", "agent"), new XAttribute("value", Clean(suite.Agent))),
				suite.Arm is null ? null : new XElement("property", new XAttribute("name", "arm"), new XAttribute("value", Clean(suite.Arm)))
			)
		);
		count = suite.Results.Count;
		failed = 0;
		errored = 0;
		seconds = 0;
		foreach (var result in suite.Results)
		{
			var duration = result.Transcript.Usage?.Duration?.TotalSeconds ?? 0;
			seconds += duration;
			var name = repeated ? $"{result.ScenarioId} (trial {result.Trial})" : result.ScenarioId;
			var test = new XElement(
				"testcase",
				new XAttribute("classname", Clean(suite.Name)),
				new XAttribute("name", Clean(name)),
				new XAttribute("time", Seconds(duration))
			);
			if (!result.Pass)
			{
				var lines = Failures.Lines(result);
				var isError = Failures.IsRunError(result);
				if (isError)
					errored++;
				else
					failed++;
				var problem = new XElement(
					isError ? "error" : "failure",
					new XAttribute("message", Clean(lines[0])),
					new XAttribute("type", isError ? "silk.run" : Type(result))
				);
				problem.Value = Clean(string.Join("\n", lines));
				test.Add(problem);
			}

			test.Add(new XElement("system-out", Clean(Details(result))));
			element.Add(test);
		}

		element.SetAttributeValue("tests", Number(count));
		element.SetAttributeValue("failures", Number(failed));
		element.SetAttributeValue("errors", Number(errored));
		element.SetAttributeValue("skipped", "0");
		element.SetAttributeValue("time", Seconds(seconds));
		return element;
	}

	/// <summary>A deterministic problem outranks a rubric one, as it does for the verdict.</summary>
	private static string Type(ScenarioResult result) =>
		result.StructuralViolations.Count > 0 ? "silk.check" : (result.OutcomeViolations ?? []).Count > 0 ? "silk.outcome" : "silk.rubric";

	/// <summary>What the agent did, for a reader who opens the test case: its tool calls, its usage and its final answer.</summary>
	private static string Details(ScenarioResult result)
	{
		var sb = new StringBuilder();
		sb.Append("tool calls: ").AppendLine(
			result.Transcript.ToolCalls.Count == 0 ? "(none)" : string.Join(", ", result.Transcript.ToolCalls.Select(c => c.Qualified))
		);
		if (result.Transcript.Usage is { } usage)
		{
			List<string> parts = [];
			if (usage.Turns is { } turns)
				parts.Add(string.Create(CultureInfo.InvariantCulture, $"{turns} turns"));
			if (usage.InputTokens is { } input)
				parts.Add(string.Create(CultureInfo.InvariantCulture, $"{input} in"));
			if (usage.OutputTokens is { } output)
				parts.Add(string.Create(CultureInfo.InvariantCulture, $"{output} out"));
			if (usage.CostUsd is { } cost)
				parts.Add($"${cost.ToString("0.0000", CultureInfo.InvariantCulture)}{(usage.CostEstimated ? " (estimated)" : "")}");
			if (parts.Count > 0)
				sb.Append("usage: ").AppendLine(string.Join(", ", parts));
		}

		if (result.Transcript.FinalAnswer is { } answer)
			sb.AppendLine("final answer:").AppendLine(answer);
		return sb.ToString().TrimEnd();
	}

	private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

	private static string Seconds(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

	/// <summary>XML 1.0 cannot carry most control characters or a lone surrogate, and agents' output can hold both: replace them.</summary>
	internal static string Clean(string text)
	{
		StringBuilder? sb = null;
		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			var valid = c is '\t' or '\n' or '\r' or (>= ' ' and < '\uD800') or (>= '\uE000' and < '\uFFFE');
			if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
			{
				sb?.Append(c).Append(text[i + 1]);
				i++;
				continue;
			}

			if (!valid && sb is null)
				sb = new StringBuilder(text, 0, i, text.Length);
			sb?.Append(valid ? c : '\uFFFD');
		}

		return sb?.ToString() ?? text;
	}
}
