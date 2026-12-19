using System.Text.Json.Nodes;
using Nullean.Silk.Facts;
using Nullean.Silk.Inspecting;
using Nullean.Silk.Model;

namespace Nullean.Silk.Cli;

internal sealed partial class SilkCli
{
	/// <summary>What <c>silk status</c> and <c>silk accept</c> are asked about facts.</summary>
	/// <param name="Enabled">Keep facts even when the baseline has none yet (the first run).</param>
	/// <param name="Freshness">Freshness results (<c>freshness.json</c>) whose verdicts are kept as evidence.</param>
	/// <param name="Judge">The model that decides whether reworded prose means the same, or null to report any wording change.</param>
	internal sealed record FactOptions(bool Enabled, IReadOnlyList<string> Freshness, JudgeChoice? Judge);

	private sealed record FactsState(IReadOnlyList<FactStanding> Standing, IReadOnlyList<string> Problems);

	/// <summary>
	/// Collects the facts silk can learn without an agent (every server's tools, every skill's folder, any freshness result) and compares
	/// them with the accepted ones. A server that cannot be inspected is a problem and never makes its accepted facts an orphan.
	/// </summary>
	private async Task<FactsState?> StandFactsAsync(
		Suite suite,
		string suiteDirectory,
		string baseline,
		FactOptions options,
		CancellationToken cancellationToken
	)
	{
		List<FactSet> current = [];
		List<string> problems = [];
		HashSet<string> kinds = [FactKinds.Surface, FactKinds.Skill];
		HashSet<string> failed = [with(StringComparer.Ordinal)];

		foreach (var server in suite.Mcp)
			try
			{
				var surface = await McpInspector.InspectAsync(
					server,
					suiteDirectory,
					environment,
					TimeSpan.FromSeconds(30),
					createLinkHandler?.Invoke(),
					cancellationToken
				).ConfigureAwait(false);
				current.Add(FactCollectors.FromSurface(surface));
			}
			catch (McpInspectException e)
			{
				failed.Add($"{FactKinds.Surface}/{server.Name}");
				problems.Add($"server '{server.Name}' could not be inspected: {e.Message}");
			}

		foreach (var skill in (suite.Skills ?? [])
			.Concat((suite.Arms ?? new Dictionary<string, IReadOnlyList<string>>()).Values.SelectMany(a => a))
			.Select(s => Path.GetFullPath(s, suiteDirectory).TrimEnd(Path.DirectorySeparatorChar))
			.Distinct(StringComparer.Ordinal))
		{
			if (!File.Exists(Path.Combine(skill, "SKILL.md")))
			{
				problems.Add($"skill folder {skill} has no SKILL.md");
				continue;
			}

			current.Add(FactCollectors.FromSkill(skill));
		}

		foreach (var file in options.Freshness)
			try
			{
				current.Add(
					FactCollectors.FromFreshness(
						JsonNode.Parse(await File.ReadAllTextAsync(Path.GetFullPath(file, currentDirectory), cancellationToken).ConfigureAwait(false))!
					)
				);
				kinds.Add(FactKinds.Evidence);
			}
			catch (Exception e) when (e is FormatException or IOException or System.Text.Json.JsonException)
			{
				error.WriteLine($"--freshness {file}: {e.Message}");
				return null;
			}

		IProseComparer? prose = null;
		if (options.Judge is { } choice)
			try
			{
				prose = new ChatProseComparer((createChat ?? throw new InvalidOperationException("this build has no chat model.")).Invoke(choice, 2000));
			}
			catch (InvalidOperationException e)
			{
				error.WriteLine(e.Message);
				return null;
			}

		IReadOnlyDictionary<string, FactSet> accepted;
		try
		{
			accepted = FactStore.Read(baseline);
		}
		catch (Exception e) when (e is FormatException or IOException)
		{
			error.WriteLine(e.Message);
			return null;
		}

		var standing = await FactStore.StandAsync(accepted, current, kinds, prose, cancellationToken).ConfigureAwait(false);
		return new FactsState([.. standing.Where(s => !(s.State == FactState.Orphan && failed.Contains($"{s.Kind}/{s.Subject}")))], problems);
	}

	private static string Shorten(string? text) =>
		text is null ? "(none)" : FactCompare.Fold(text).Length <= 70 ? FactCompare.Fold(text) : FactCompare.Fold(text)[..67] + "...";

	private static string Describe(FactState state) => state switch
	{
		FactState.New => "new",
		FactState.Orphan => "orphan",
		FactState.Changed => "changed",
		_ => "ok",
	};
}
