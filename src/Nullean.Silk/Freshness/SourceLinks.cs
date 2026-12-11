using System.Globalization;
using System.Text.RegularExpressions;

namespace Nullean.Silk.Freshness;

/// <summary>A documentation URL a skill cites.</summary>
/// <param name="Url">The URL as written.</param>
/// <param name="File">The file it is in, relative to the skill folder with forward slashes.</param>
/// <param name="Line">The 1-based line of its first use.</param>
public sealed record SourceLink(string Url, string File, int Line);

/// <summary>What fetching a cited URL showed.</summary>
public enum LinkStatus
{
	/// <summary>The page answers.</summary>
	Ok,

	/// <summary>The page answers, at another address: the skill cites a page that has moved.</summary>
	Moved,

	/// <summary>The page is gone (404 or 410).</summary>
	Broken,

	/// <summary>The page could not be checked (a network error, a timeout, a server error).</summary>
	Unreachable,
}

/// <summary>The outcome for one cited URL.</summary>
/// <param name="Link">The citation.</param>
/// <param name="Status">What was found.</param>
/// <param name="Http">The last HTTP status, or null when no response came.</param>
/// <param name="FinalUrl">Where a redirect ended, or null.</param>
/// <param name="Detail">A short reason for anything but <see cref="LinkStatus.Ok"/>.</param>
public sealed record LinkResult(SourceLink Link, LinkStatus Status, int? Http, string? FinalUrl, string? Detail);

/// <summary>
/// The pages a skill cites as its sources, checked with plain HTTP and no model: a page that is gone or has moved is a stale source,
/// whatever the text of the skill says. Only the URLs themselves are fetched, never anything from the skill's content.
/// </summary>
public static partial class SourceLinks
{
	/// <summary>How many redirects are followed before giving up.</summary>
	internal const int MaxRedirects = 5;

	/// <summary>Whether a URL is on elastic.co or one of its subdomains.</summary>
	/// <param name="uri">The URL.</param>
	public static bool IsElastic(Uri uri) =>
		uri.Host.Equals("elastic.co", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".elastic.co", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The http(s) URLs in <c>SKILL.md</c> and the Markdown under <c>references/</c>, once each (by address without the fragment), at the place
	/// they are first used. A URL with a placeholder (<c>{id}</c>, <c>&lt;host&gt;</c>, <c>$VAR</c>) is not a page and is left out.
	/// </summary>
	/// <param name="skillDirectory">The skill folder.</param>
	/// <param name="include">Which URLs to keep.</param>
	public static IReadOnlyList<SourceLink> Extract(string skillDirectory, Func<Uri, bool> include)
	{
		List<string> files = ["SKILL.md"];
		var references = Path.Combine(skillDirectory, "references");
		if (Directory.Exists(references))
			files.AddRange(
				Directory
					.EnumerateFiles(references, "*.md", SearchOption.AllDirectories)
					.Select(f => Path.GetRelativePath(skillDirectory, f).Replace('\\', '/'))
					.Order(StringComparer.Ordinal)
			);
		List<SourceLink> links = [];
		HashSet<string> seen = [];
		foreach (var file in files)
		{
			var path = Path.Combine(skillDirectory, file);
			if (!File.Exists(path))
				continue;
			var lines = File.ReadAllLines(path);
			for (var i = 0; i < lines.Length; i++)
				foreach (Match m in UrlPattern().Matches(lines[i]))
				{
					var url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', '*', '_', '\'');
					if (url.IndexOfAny(['{', '}', '<', '>', '$', '*', '|']) >= 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !include(uri))
						continue;
					if (seen.Add(Key(uri)))
						links.Add(new SourceLink(url, file, i + 1));
				}
		}

		return links;
	}

	/// <summary>Fetches every cited URL, a few at a time, following redirects by hand so a moved page is seen.</summary>
	/// <param name="links">The citations.</param>
	/// <param name="http">A client whose handler does not follow redirects itself.</param>
	/// <param name="concurrency">How many requests run at once.</param>
	/// <param name="cancellationToken">Cancels the checks.</param>
	public static async Task<IReadOnlyList<LinkResult>> CheckAsync(
		IReadOnlyList<SourceLink> links,
		HttpClient http,
		int concurrency,
		CancellationToken cancellationToken
	)
	{
		var gate = new SemaphoreSlim(Math.Max(1, concurrency));
		var results = await Task.WhenAll(links.Select(async link =>
		{
			await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				return await CheckOneAsync(link, http, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				gate.Release();
			}
		})).ConfigureAwait(false);
		return results;
	}

	/// <summary>The citations that are not fine, as findings: a gone page is stale, a moved one is moved, one that could not be checked is unverifiable.</summary>
	/// <param name="results">The outcomes.</param>
	public static IReadOnlyList<FreshnessFinding> ToFindings(IReadOnlyList<LinkResult> results) =>
		[
			.. results.Where(r => r.Status != LinkStatus.Ok).Select(r =>
			{
				var (verdict, why) = r.Status switch
				{
					LinkStatus.Broken => (FreshnessVerdict.Stale, $"the page is gone (HTTP {r.Http?.ToString(CultureInfo.InvariantCulture)})."),
					LinkStatus.Moved => (FreshnessVerdict.Moved, $"the page has moved to {r.FinalUrl}."),
					_ => (FreshnessVerdict.Unverifiable, $"the page could not be checked: {r.Detail}."),
				};
				return new FreshnessFinding(
					$"cites the source `{r.Link.Url}`",
					r.Link.File,
					r.Status == LinkStatus.Moved ? r.FinalUrl : r.Link.Url,
					verdict,
					null,
					why,
					"checked by silk over HTTP, not by the agent.",
					null
				);
			}),
		];

	private static async Task<LinkResult> CheckOneAsync(SourceLink link, HttpClient http, CancellationToken cancellationToken)
	{
		var current = new Uri(link.Url);
		var start = current;
		try
		{
			for (var hop = 0; hop <= MaxRedirects; hop++)
			{
				using var request = new HttpRequestMessage(HttpMethod.Get, current);
				using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
				var code = (int)response.StatusCode;
				if (code is >= 300 and < 400 && response.Headers.Location is { } location)
				{
					current = location.IsAbsoluteUri ? location : new Uri(current, location);
					continue;
				}

				// 405: the address exists but does not serve GET (an MCP endpoint), which is not a stale source.
				if (code is (>= 200 and < 300) or 405)
					return Key(current) == Key(start)
						? new LinkResult(link, LinkStatus.Ok, code, null, null)
						: new LinkResult(link, LinkStatus.Moved, code, current.ToString(), "redirected");
				if (code is 404 or 410)
					return new LinkResult(link, LinkStatus.Broken, code, null, $"HTTP {code}");
				return new LinkResult(link, LinkStatus.Unreachable, code, null, $"HTTP {code}");
			}

			return new LinkResult(link, LinkStatus.Unreachable, null, null, $"more than {MaxRedirects} redirects");
		}
		catch (HttpRequestException e)
		{
			return new LinkResult(link, LinkStatus.Unreachable, null, null, e.Message);
		}
		catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return new LinkResult(link, LinkStatus.Unreachable, null, null, "timed out");
		}
	}

	/// <summary>An address without its fragment and trailing slash, host and scheme in lower case: two spellings of one page compare equal.</summary>
	internal static string Key(Uri uri) => (uri.Scheme + "://" + uri.Host.ToLowerInvariant() + uri.AbsolutePath.TrimEnd('/') + uri.Query).ToString();

	[GeneratedRegex(@"https?://[^\s\)\]""`]+", RegexOptions.IgnoreCase)]
	private static partial Regex UrlPattern();
}
