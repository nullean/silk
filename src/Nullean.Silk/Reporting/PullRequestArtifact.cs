using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nullean.Silk.Reporting;

/// <summary>The pull request a job runs for, read from the runner's environment and event file.</summary>
/// <param name="Repository"><c>owner/name</c>.</param>
/// <param name="Number">The pull request number.</param>
/// <param name="HeadSha">The head commit the workflow was triggered for, not the merge commit <c>GITHUB_SHA</c> names.</param>
/// <param name="ApiUrl">The API root, <c>https</c> only, without a trailing slash.</param>
public sealed record PullRequestTarget(string Repository, int Number, string HeadSha, string ApiUrl);

/// <summary>What publishing did: <see cref="Published"/>, or <see cref="Message"/> says why not. Never an exception: a report is an extra and must not fail a run.</summary>
public sealed record PublishResult(bool Published, string Message);

/// <summary>
/// Publishes the run's report (<see cref="HtmlReport"/>) to a pull request as an artifact (<c>PUT /repos/{repo}/pulls/{n}/artifacts/{name}</c>, GitHub's
/// pull request artifacts, in public preview), tied to the head commit; a second publish under the same name saves a new version. The
/// token comes from <c>GITHUB_TOKEN</c> in the environment only, goes only to the host of <c>GITHUB_API_URL</c> and only over https, never
/// follows a redirect and never appears in a message. Publishing is refused for a <c>pull_request_target</c> run, a pull request from a
/// fork or of another repository, a closed pull request, and one that moved to a newer commit while the run took place.
/// </summary>
public static partial class PullRequestArtifact
{
	/// <summary>GitHub's rule for an artifact name: starts and ends with a letter or number, with letters, numbers, spaces, periods, hyphens and underscores between.</summary>
	[GeneratedRegex(@"^[\p{L}\p{N}]([\p{L}\p{N}\p{M} ._-]*[\p{L}\p{N}])?$", RegexOptions.CultureInvariant)]
	private static partial Regex ValidName();

	/// <summary>Whether <paramref name="name"/> is an acceptable artifact name.</summary>
	public static bool IsValidName(string name) => name.Length is > 0 and <= 100 && ValidName().IsMatch(name);

	/// <summary>
	/// The pull request this job runs for. Returns <see langword="null"/> and says why in <paramref name="reason"/> when it is not a job a
	/// report can be published from.
	/// </summary>
	/// <param name="environment">Reads an environment variable.</param>
	/// <param name="reason">Why there is no target.</param>
	public static PullRequestTarget? Resolve(Func<string, string?> environment, out string reason)
	{
		string? Get(string name) => environment(name) is { } v && !string.IsNullOrWhiteSpace(v) ? v : null;

		reason = string.Empty;
		var eventName = Get("GITHUB_EVENT_NAME");
		if (eventName is null)
		{
			reason = "this is not a GitHub Actions job (GITHUB_EVENT_NAME is not set)";
			return null;
		}

		if (eventName == "pull_request_target")
		{
			reason =
				"pull_request_target runs with a token that can write, and publishing from it would put output of the pull request's code under that token";
			return null;
		}

		if (eventName != "pull_request")
		{
			reason = $"the event is '{eventName}', not a pull request";
			return null;
		}

		var repository = Get("GITHUB_REPOSITORY");
		var eventPath = Get("GITHUB_EVENT_PATH");
		if (repository is null || eventPath is null || !File.Exists(eventPath))
		{
			reason = "GITHUB_REPOSITORY or GITHUB_EVENT_PATH is missing";
			return null;
		}

		var api = (Get("GITHUB_API_URL") ?? "https://api.github.com").TrimEnd('/');
		if (!Uri.TryCreate(api, UriKind.Absolute, out var apiUri) || apiUri.Scheme != Uri.UriSchemeHttps)
		{
			reason = "GITHUB_API_URL is not an https URL, so the token would not be sent to it";
			return null;
		}

		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(eventPath, Encoding.UTF8));
			var pull = document.RootElement.GetProperty("pull_request");
			var number = pull.GetProperty("number").GetInt32();
			var head = pull.GetProperty("head");
			var sha = head.GetProperty("sha").GetString();
			var baseRepo = pull.GetProperty("base").GetProperty("repo").GetProperty("full_name").GetString();
			var headRepo = head.TryGetProperty("repo", out var h) && h.ValueKind == JsonValueKind.Object ? h.GetProperty("full_name").GetString() : null;
			if (!string.Equals(baseRepo, repository, StringComparison.OrdinalIgnoreCase))
			{
				reason = $"the pull request's base is {baseRepo}, not {repository}";
				return null;
			}

			if (!string.Equals(headRepo, baseRepo, StringComparison.OrdinalIgnoreCase))
			{
				reason = "the pull request is from a fork, whose token cannot write to it";
				return null;
			}

			if (sha is not { Length: >= 40 } || number < 1)
			{
				reason = "the event file has no head commit";
				return null;
			}

			return new PullRequestTarget(repository, number, sha, api);
		}
		catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IOException)
		{
			reason = $"the event file could not be read ({e.GetType().Name})";
			return null;
		}
	}

	/// <summary>
	/// Publishes <paramref name="html"/> as the artifact <paramref name="name"/> of the pull request: an <c>embedded_html</c> artifact, tied
	/// to the head commit.
	/// </summary>
	/// <param name="http">The client to send with. It must not follow redirects, so the token stays with the host it was meant for.</param>
	/// <param name="target">The pull request.</param>
	/// <param name="name">The artifact name; see <see cref="IsValidName"/>.</param>
	/// <param name="html">The report page.</param>
	/// <param name="token">The token to publish with; it needs <c>pull-requests: write</c>.</param>
	/// <param name="cancel">Cancels the requests.</param>
	public static async Task<PublishResult> PublishAsync(
		HttpClient http,
		PullRequestTarget target,
		string name,
		string html,
		string token,
		CancellationToken cancel = default
	)
	{
		try
		{
			var pullUrl = $"{target.ApiUrl}/repos/{target.Repository}/pulls/{target.Number}";

			// The pull request may have closed or moved on while the run took place: a report of an older commit is wrong for the new one.
			if (await CheckPullRequestAsync(http, target, pullUrl, token, cancel).ConfigureAwait(false) is { } refused)
				return new PublishResult(false, refused);

			var json = new MemoryStream();
			await using (var writer = new Utf8JsonWriter(json))
			{
				writer.WriteStartObject();
				writer.WriteString("type", "embedded_html");
				writer.WriteString("commit_oid", target.HeadSha);
				writer.WriteString("body", html);
				writer.WriteEndObject();
			}

			using var put = Request(HttpMethod.Put, $"{pullUrl}/artifacts/{Uri.EscapeDataString(name)}", token, json.ToArray());
			using var result = await http.SendAsync(put, cancel).ConfigureAwait(false);
			return result.IsSuccessStatusCode
				? new PublishResult(true, $"Published the pull request artifact '{name}' to {target.Repository}#{target.Number}.")
				: new PublishResult(false, await Refused(result, $"publishing '{name}'", token, cancel).ConfigureAwait(false));
		}
		catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return new PublishResult(false, $"GitHub could not be reached ({e.GetType().Name}: {Cut(e.Message, token)})");
		}
	}

	/// <summary>
	/// Removes the artifact <paramref name="name"/> this token published earlier, for a run in which nothing got better: an older version
	/// stays on the pull request, marked outdated, and would say something that is no longer so. GitHub deletes by name only the caller's
	/// own artifact, and a <c>404</c> means there was none, which is not worth a word. Nothing is removed when the pull request is closed or
	/// has moved on to another commit, since the run for that commit decides.
	/// </summary>
	/// <param name="http">The client to send with. It must not follow redirects.</param>
	/// <param name="target">The pull request.</param>
	/// <param name="name">The artifact name.</param>
	/// <param name="token">The token; it needs <c>pull-requests: write</c>.</param>
	/// <param name="cancel">Cancels the requests.</param>
	public static async Task<PublishResult> RetractAsync(
		HttpClient http,
		PullRequestTarget target,
		string name,
		string token,
		CancellationToken cancel = default
	)
	{
		try
		{
			var pullUrl = $"{target.ApiUrl}/repos/{target.Repository}/pulls/{target.Number}";
			if (await CheckPullRequestAsync(http, target, pullUrl, token, cancel).ConfigureAwait(false) is { } refused)
				return new PublishResult(false, refused);
			using var delete = Request(HttpMethod.Delete, $"{pullUrl}/artifacts/{Uri.EscapeDataString(name)}", token, null);
			using var result = await http.SendAsync(delete, cancel).ConfigureAwait(false);
			if (result.StatusCode == HttpStatusCode.NotFound)
				return new PublishResult(false, string.Empty);
			return result.IsSuccessStatusCode
				? new PublishResult(true, $"Removed the earlier pull request artifact '{name}' from {target.Repository}#{target.Number}: nothing got better.")
				: new PublishResult(false, await Refused(result, $"removing '{name}'", token, cancel).ConfigureAwait(false));
		}
		catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return new PublishResult(false, $"GitHub could not be reached ({e.GetType().Name}: {Cut(e.Message, token)})");
		}
	}

	/// <summary>Why the pull request is no longer the one the job ran for (closed, or at another commit), or <see langword="null"/> when it is.</summary>
	internal static async Task<string?> CheckPullRequestAsync(HttpClient http, PullRequestTarget target, string pullUrl, string token, CancellationToken cancel)
	{
		using var read = Request(HttpMethod.Get, pullUrl, token, null);
		using var response = await http.SendAsync(read, cancel).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
			return await Refused(response, "reading the pull request", token, cancel).ConfigureAwait(false);
		using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
		var state = body.RootElement.GetProperty("state").GetString();
		var sha = body.RootElement.GetProperty("head").GetProperty("sha").GetString();
		if (state != "open")
			return $"the pull request is {state}";
		return string.Equals(sha, target.HeadSha, StringComparison.OrdinalIgnoreCase)
			? null
			: $"the pull request moved on to {sha?[..Math.Min(sha.Length, 12)]} while the run took place on {target.HeadSha[..12]}; the run for the new commit publishes its own report";
	}

	internal static HttpRequestMessage Request(HttpMethod method, string url, string token, byte[]? json)
	{
		var request = new HttpRequestMessage(method, url);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Headers.Accept.ParseAdd("application/vnd.github+json");
		request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
		request.Headers.UserAgent.ParseAdd("silk-pr-artifact");
		if (json is not null)
		{
			request.Content = new ByteArrayContent(json);
			request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
		}

		return request;
	}

	/// <summary>Says what GitHub refused and the likeliest reason, without the response body beyond its <c>message</c> and never the token.</summary>
	internal static async Task<string> Refused(HttpResponseMessage response, string what, string token, CancellationToken cancel)
	{
		string? message = null;
		try
		{
			using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
			message = body.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
		}
		catch (JsonException)
		{
			// Not JSON: the status line is enough.
		}

		var hint = response.StatusCode switch
		{
			HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized =>
				"the token needs 'pull-requests: write' (add it to the job's permissions), and a pull request from a fork gets a read-only token",
			HttpStatusCode.NotFound =>
				"pull request artifacts are in public preview: the repository may not have them yet, or the token cannot see the pull request",
			_ => null,
		};
		var line = $"GitHub refused {what}: HTTP {(int)response.StatusCode}";
		if (message is { Length: > 0 })
			line += $" ({Cut(message, token)})";
		return hint is null ? line : $"{line}. {hint}";
	}

	internal static string Cut(string text, string token)
	{
		text = text.Replace(token, "***", StringComparison.Ordinal).ReplaceLineEndings(" ");
		return text.Length > 200 ? text[..200] + "..." : text;
	}
}
