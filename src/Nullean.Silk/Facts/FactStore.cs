using System.Text;

namespace Nullean.Silk.Facts;

/// <summary>How one set of facts stands against its accepted baseline.</summary>
public enum FactState
{
	/// <summary>Nothing significant changed.</summary>
	Unchanged,

	/// <summary>Something significant changed.</summary>
	Changed,

	/// <summary>There is no accepted set for it yet.</summary>
	New,

	/// <summary>An accepted set exists for something that is no longer there.</summary>
	Orphan,
}

/// <summary>The standing of one set of facts.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Subject">The subject.</param>
/// <param name="State">How it stands.</param>
/// <param name="Diff">The comparison, for a changed set.</param>
/// <param name="Current">The set as it is now; null for an orphan.</param>
public sealed record FactStanding(string Kind, string Subject, FactState State, FactDiff? Diff, FactSet? Current)
{
	/// <summary>Whether it needs a person's decision.</summary>
	public bool Pending => State != FactState.Unchanged;
}

/// <summary>
/// The accepted facts of a suite, kept in its baseline folder as <c>facts/&lt;kind&gt;/&lt;subject&gt;.json</c>, beside the per-scenario files
/// that record how the agent behaved. A change that is significant is written next to the accepted file as <c>&lt;subject&gt;.received.json</c>
/// for review (untracked, like a snapshot test's received file) and is accepted with <c>silk accept</c>.
/// </summary>
public static class FactStore
{
	/// <summary>The folder inside a baseline that holds the facts.</summary>
	public const string FolderName = "facts";

	/// <summary>What a file of changes awaiting review ends with.</summary>
	public const string ReceivedSuffix = ".received.json";

	/// <summary>Whether a baseline folder holds accepted facts.</summary>
	/// <param name="baseline">The baseline folder.</param>
	public static bool Exists(string baseline) => Directory.Exists(Path.Combine(baseline, FolderName));

	/// <summary>The path of an accepted set.</summary>
	/// <param name="baseline">The baseline folder.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="subject">The subject.</param>
	public static string PathOf(string baseline, string kind, string subject) => Path.Combine(baseline, FolderName, kind, FileName(subject) + ".json");

	/// <summary>The path of a set awaiting review.</summary>
	/// <param name="baseline">The baseline folder.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="subject">The subject.</param>
	public static string ReceivedPathOf(string baseline, string kind, string subject) =>
		Path.Combine(baseline, FolderName, kind, FileName(subject) + ReceivedSuffix);

	private static string FileName(string subject)
	{
		var sb = new StringBuilder();
		foreach (var c in subject)
			sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
		return sb.Length == 0 ? "_" : sb.ToString();
	}

	/// <summary>Reads every accepted set of a baseline, by <c>kind/subject</c>.</summary>
	/// <param name="baseline">The baseline folder.</param>
	/// <exception cref="FormatException">A file is not a facts file.</exception>
	public static IReadOnlyDictionary<string, FactSet> Read(string baseline)
	{
		Dictionary<string, FactSet> all = [with(StringComparer.Ordinal)];
		var root = Path.Combine(baseline, FolderName);
		if (!Directory.Exists(root))
			return all;
		foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
		{
			if (file.EndsWith(ReceivedSuffix, StringComparison.Ordinal))
				continue;
			try
			{
				var set = FactSet.FromJson(File.ReadAllText(file));
				all[set.Key] = set;
			}
			catch (FormatException e)
			{
				throw new FormatException($"{file}: {e.Message}", e);
			}
		}

		return all;
	}

	/// <summary>Writes an accepted set and removes the file awaiting review for it.</summary>
	/// <param name="baseline">The baseline folder.</param>
	/// <param name="set">The set.</param>
	public static void Accept(string baseline, FactSet set)
	{
		var path = PathOf(baseline, set.Kind, set.Subject);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, set.ToJson(), new UTF8Encoding(false));
		DeleteIfThere(ReceivedPathOf(baseline, set.Kind, set.Subject));
	}

	private static void DeleteIfThere(string path)
	{
		if (File.Exists(path))
			File.Delete(path);
	}

	/// <summary>Removes an accepted set, and its file awaiting review.</summary>
	/// <param name="baseline">The baseline folder.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="subject">The subject.</param>
	public static void Remove(string baseline, string kind, string subject)
	{
		DeleteIfThere(PathOf(baseline, kind, subject));
		DeleteIfThere(ReceivedPathOf(baseline, kind, subject));
	}

	/// <summary>Writes a set for review next to its accepted file, or removes a stale one when there is nothing to review.</summary>
	/// <param name="baseline">The baseline folder.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="subject">The subject.</param>
	/// <param name="received">What to write, or null to remove the file.</param>
	public static void SetReceived(string baseline, string kind, string subject, FactSet? received)
	{
		var path = ReceivedPathOf(baseline, kind, subject);
		if (received is null)
		{
			DeleteIfThere(path);
			return;
		}

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, received.ToJson(), new UTF8Encoding(false));
	}

	/// <summary>
	/// Compares the current sets with the accepted ones. A set with no accepted counterpart is new; an accepted set of a kind in
	/// <paramref name="kinds"/> with no current counterpart is an orphan (a kind not collected this time is left alone).
	/// </summary>
	/// <param name="accepted">The accepted sets, by <c>kind/subject</c>.</param>
	/// <param name="current">The current sets.</param>
	/// <param name="kinds">The kinds that were collected.</param>
	/// <param name="prose">The judge for wording, or null.</param>
	/// <param name="cancellationToken">Cancels the judge calls.</param>
	public static async Task<IReadOnlyList<FactStanding>> StandAsync(
		IReadOnlyDictionary<string, FactSet> accepted,
		IReadOnlyList<FactSet> current,
		IReadOnlySet<string> kinds,
		IProseComparer? prose,
		CancellationToken cancellationToken
	)
	{
		List<FactStanding> all = [];
		foreach (var now in current.OrderBy(s => s.Kind, StringComparer.Ordinal).ThenBy(s => s.Subject, StringComparer.Ordinal))
		{
			if (!accepted.TryGetValue(now.Key, out var was))
			{
				all.Add(new FactStanding(now.Kind, now.Subject, FactState.New, null, now));
				continue;
			}

			var diff = await FactCompare.CompareAsync(was, now, prose, cancellationToken).ConfigureAwait(false);
			all.Add(new FactStanding(now.Kind, now.Subject, diff.Significant ? FactState.Changed : FactState.Unchanged, diff, now));
		}

		var present = current.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
		foreach (var gone in accepted.Values.Where(s => kinds.Contains(s.Kind) && !present.Contains(s.Key)).OrderBy(s => s.Key, StringComparer.Ordinal))
			all.Add(new FactStanding(gone.Kind, gone.Subject, FactState.Orphan, null, null));
		return all;
	}
}
