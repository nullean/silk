using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Nullean.Silk.Reporting;

/// <summary>One axis of one suite, as the pull request comment reads it.</summary>
/// <param name="Axis">The axis's name.</param>
/// <param name="Direction">Which way it moved.</param>
/// <param name="Headline">What moved, in one line.</param>
public sealed record AxisCell(string Axis, Direction Direction, string Headline);

/// <summary>
/// What one suite's run says about each axis it could read, written beside the run (<c>axes.json</c>) so a later job can put the suites of a
/// pull request in one comment (<see cref="PullRequestComment"/>).
/// </summary>
/// <param name="Suite">The suite's name.</param>
/// <param name="Agent">The agent that ran.</param>
/// <param name="Commit">The commit the run tested, or null.</param>
/// <param name="Artifact">The name of the pull request artifact this run published, or null when it published none.</param>
/// <param name="Cells">The axes that could be read.</param>
public sealed record AxisSummary(string Suite, string Agent, string? Commit, string? Artifact, IReadOnlyList<AxisCell> Cells)
{
	/// <summary>The file name beside a run.</summary>
	public const string FileName = "axes.json";

	/// <summary>The summary as JSON.</summary>
	public string ToJson()
	{
		using var stream = new MemoryStream();
		using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
		{
			w.WriteStartObject();
			w.WriteString("suite", Suite);
			w.WriteString("agent", Agent);
			if (Commit is not null)
				w.WriteString("commit", Commit);
			if (Artifact is not null)
				w.WriteString("artifact", Artifact);
			w.WriteStartArray("axes");
			foreach (var c in Cells)
			{
				w.WriteStartObject();
				w.WriteString("axis", c.Axis);
				w.WriteString("direction", c.Direction.ToString().ToLowerInvariant());
				w.WriteString("headline", c.Headline);
				w.WriteEndObject();
			}

			w.WriteEndArray();
			w.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>Reads a summary written by <see cref="ToJson"/>.</summary>
	/// <exception cref="FormatException">The JSON is not a summary.</exception>
	public static AxisSummary FromJson(string json)
	{
		try
		{
			using var d = JsonDocument.Parse(json);
			var r = d.RootElement;

			static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

			List<AxisCell> cells = [];
			foreach (var a in r.GetProperty("axes").EnumerateArray())
			{
				if (!Enum.TryParse<Direction>(Str(a, "direction"), true, out var direction))
					throw new FormatException("an axis has no known direction.");
				cells.Add(new AxisCell(Str(a, "axis") ?? throw new FormatException("an axis has no name."), direction, Str(a, "headline") ?? ""));
			}

			return new AxisSummary(
				Str(r, "suite") ?? throw new FormatException("no suite."),
				Str(r, "agent") ?? "",
				Str(r, "commit"),
				Str(r, "artifact"),
				cells
			);
		}
		catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
		{
			throw new FormatException($"not an axis summary ({e.GetType().Name}).", e);
		}
	}
}

/// <summary>
/// The pull request's one comment from silk: a table over every axis of the docs with which way it moved (up, down, the same, mixed, or not
/// compared) and in which suites, linking to the pull request's artifacts for the suites that published one. It is one comment, found by a
/// hidden marker and updated in place by the next run, so a pull request never collects a comment per push. The suites' runs are separate
/// jobs; whichever job comes after them reads their <see cref="AxisSummary"/> files and calls <see cref="UpsertAsync"/>.
/// </summary>
public static class PullRequestComment
{
	/// <summary>The hidden marker that identifies silk's comment.</summary>
	public const string Marker = "<!-- silk-pr-summary -->";

	/// <summary>Every axis of the docs, in the docs' order, with its principle.</summary>
	private static readonly (string Group, string Axis)[] AllAxes =
	[
		("Discovery", "Form"),
		("Discovery", "Trigger"),
		("Discovery", "Contest"),
		("Execution", "Handling"),
		("Execution", "Outcome"),
		("Execution", "Safety"),
		("Value", "Uplift"),
		("Value", "Truth"),
		("Value", "Cost"),
		("Durability", "Reliability"),
		("Durability", "Drift"),
	];

	private static string Icon(Direction d) => d switch
	{
		Direction.Better => "🟢",
		Direction.Worse => "🔴",
		Direction.Mixed => "🟡",
		_ => "⚪",
	};

	private static string Word(Direction d) => d switch
	{
		Direction.Better => "better",
		Direction.Worse => "worse",
		Direction.Mixed => "mixed",
		_ => "the same",
	};

	/// <summary>The direction of an axis over several suites: better and worse together are mixed.</summary>
	private static Direction Combine(IEnumerable<Direction> all)
	{
		var list = all.ToList();
		var better = list.Any(d => d is Direction.Better or Direction.Mixed);
		var worse = list.Any(d => d is Direction.Worse or Direction.Mixed);
		return better && worse ? Direction.Mixed : better ? Direction.Better : worse ? Direction.Worse : Direction.Same;
	}

	/// <summary>Whether any suite read any axis: a comment of nothing but "not compared" says nothing.</summary>
	public static bool HasContent(IReadOnlyList<AxisSummary> suites) => suites.Any(s => s.Cells.Count > 0);

	/// <summary>The comment's Markdown.</summary>
	/// <param name="suites">One summary per suite.</param>
	/// <param name="target">The pull request.</param>
	/// <param name="serverUrl">The GitHub server, <c>https://github.com</c> unless it is an Enterprise one.</param>
	/// <param name="runUrl">The workflow run's page, or null.</param>
	public static string Render(IReadOnlyList<AxisSummary> suites, PullRequestTarget target, string serverUrl = "https://github.com", string? runUrl = null)
	{
		var artifactsUrl = $"{serverUrl.TrimEnd('/')}/{target.Repository}/pull/{target.Number.ToString(CultureInfo.InvariantCulture)}/artifacts/";
		var sb = new StringBuilder();
		sb.Append(Marker).Append('\n');
		sb.Append("### silk on this pull request\n\n");
		sb.Append("Each axis compared with the last run on main. 🟢 better · 🔴 worse · 🟡 mixed · ⚪ the same · ▫️ not compared by a run\n\n");
		sb.Append("| Principle | Axis | Change | Suites |\n|---|---|---|---|\n");
		foreach (var (group, axis) in AllAxes)
		{
			var where = suites.Select(s => (Suite: s, Cell: s.Cells.FirstOrDefault(c => c.Axis == axis))).Where(x => x.Cell is not null).ToList();
			if (where.Count == 0)
			{
				sb.Append(CultureInfo.InvariantCulture, $"| {group} | {axis} | ▫️ | |\n");
				continue;
			}

			var combined = Combine(where.Select(x => x.Cell!.Direction));
			var cells = where.Select(x =>
			{
				var label = $"{Icon(x.Cell!.Direction)} {x.Suite.Suite}";
				return x.Suite.Artifact is not null && x.Cell.Direction is Direction.Better or Direction.Mixed ? $"[{label}]({artifactsUrl})" : label;
			});
			sb.Append(CultureInfo.InvariantCulture, $"| {group} | {axis} | {Icon(combined)} {Word(combined)} | {string.Join(" · ", cells)} |\n");
		}

		var published = suites.Where(s => s.Artifact is not null).Select(s => $"`{s.Artifact}`").ToList();
		sb.Append('\n');
		sb.Append(
			published.Count > 0
				? $"Pull request artifacts with the details: {string.Join(", ", published)} — [open them]({artifactsUrl}). "
				: "No suite published a pull request artifact: nothing got better. "
		);
		if (runUrl is { } url && url.StartsWith("https://", StringComparison.Ordinal))
			sb.Append(CultureInfo.InvariantCulture, $"[Workflow run]({url}). ");
		sb.Append("[Read how silk defines these axes](https://silk.nullean.net/evaluate/).\n");
		return sb.ToString();
	}

	/// <summary>
	/// Creates silk's comment on the pull request, or updates the one an earlier run left (found by <see cref="Marker"/>, and only when a bot
	/// wrote it, so a person's comment that quotes the marker is never overwritten). Refused for a pull request that closed or moved on
	/// to another commit while the run took place: the run for the new commit comments for itself.
	/// </summary>
	/// <param name="http">The client to send with. It must not follow redirects.</param>
	/// <param name="target">The pull request.</param>
	/// <param name="body">The comment, from <see cref="Render"/>.</param>
	/// <param name="token">The token; it needs <c>pull-requests: write</c>.</param>
	/// <param name="cancel">Cancels the requests.</param>
	public static async Task<PublishResult> UpsertAsync(
		HttpClient http,
		PullRequestTarget target,
		string body,
		string token,
		CancellationToken cancel = default
	)
	{
		try
		{
			var pullUrl = $"{target.ApiUrl}/repos/{target.Repository}/pulls/{target.Number}";
			if (await PullRequestArtifact.CheckPullRequestAsync(http, target, pullUrl, token, cancel).ConfigureAwait(false) is { } refused)
				return new PublishResult(false, refused);

			var issueUrl = $"{target.ApiUrl}/repos/{target.Repository}/issues";
			long? existing = null;
			for (var page = 1; page <= 10 && existing is null; page++)
			{
				using var list = PullRequestArtifact.Request(HttpMethod.Get, $"{issueUrl}/{target.Number}/comments?per_page=100&page={page}", token, null);
				using var response = await http.SendAsync(list, cancel).ConfigureAwait(false);
				if (!response.IsSuccessStatusCode)
					return new PublishResult(false, await PullRequestArtifact.Refused(response, "reading the comments", token, cancel).ConfigureAwait(false));
				using var comments = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
				var count = 0;
				foreach (var c in comments.RootElement.EnumerateArray())
				{
					count++;
					if (
						c.GetProperty("body").GetString()?.Contains(Marker, StringComparison.Ordinal) == true && c
							.GetProperty("user")
							.GetProperty("type")
							.GetString() == "Bot"
					)
					{
						existing = c.GetProperty("id").GetInt64();
						break;
					}
				}

				if (count < 100)
					break;
			}

			var json = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["body"] = body }, CommentJson.Default.DictionaryStringString);
			using var write = existing is { } id
				? PullRequestArtifact.Request(HttpMethod.Patch, $"{issueUrl}/comments/{id}", token, json)
				: PullRequestArtifact.Request(HttpMethod.Post, $"{issueUrl}/{target.Number}/comments", token, json);
			using var result = await http.SendAsync(write, cancel).ConfigureAwait(false);
			return result.IsSuccessStatusCode
				? new PublishResult(true, $"{(existing is null ? "Commented on" : "Updated the comment on")} {target.Repository}#{target.Number}.")
				: new PublishResult(false, await PullRequestArtifact.Refused(result, "the comment", token, cancel).ConfigureAwait(false));
		}
		catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return new PublishResult(false, $"GitHub could not be reached ({e.GetType().Name}: {PullRequestArtifact.Cut(e.Message, token)})");
		}
	}
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class CommentJson : System.Text.Json.Serialization.JsonSerializerContext;
