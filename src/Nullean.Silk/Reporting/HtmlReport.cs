using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Nullean.Silk.Reporting;

/// <summary>A scenario that failed in a run.</summary>
/// <param name="Scenario">The scenario's id, with its arm when the suite has arms.</param>
/// <param name="Failed">How many of its trials failed.</param>
/// <param name="Trials">How many trials ran.</param>
/// <param name="Reason">Why, from the deterministic checks (never the agent's output or a command's output): short, and safe to publish.</param>
public sealed record FailedScenario(string Scenario, int Failed, int Trials, string Reason);

/// <summary>
/// What changed in a run, as one self-contained HTML page for a pull request artifact: the title and the run on the left, the silk logo
/// on the right, the scenarios that failed, then for each axis that moved a plain table (one row per scenario or figure that got better or
/// worse: before, after and the change) with its notes underneath. It is made for suites with many scenarios or skills: a row each, no
/// card each. What stayed the same is left out, and there is no page at all when nothing moved and nothing failed. The page has no script, no network request and no picture but the inline
/// logo. Every piece of text from a suite or a run is HTML-encoded, and a <c>Content-Security-Policy</c> in a <c>&lt;meta&gt;</c> allows
/// nothing but the page's own style, by SHA-256 of exactly that text, so a missed encoding still cannot run script.
/// </summary>
public static class HtmlReport
{
	private static readonly string[] Groups = ["Discovery", "Execution", "Value", "Durability"];

	/// <summary>The page for the axes that moved and the scenarios that failed.</summary>
	/// <param name="suiteName">The suite's name.</param>
	/// <param name="agent">The agent that ran.</param>
	/// <param name="changes">The axes that moved, each with only the rows that got better or worse.</param>
	/// <param name="failures">The scenarios that failed.</param>
	/// <param name="commit">The commit the run tested, shown abbreviated, or null.</param>
	/// <param name="runUrl">The workflow run's page, linked only when it is an https URL, or null.</param>
	/// <param name="scenarioUrls">Where each scenario's file (its prompt, checks and rubric) is, by scenario id, linked only when an https URL; null for no links.</param>
	public static string Render(
		string suiteName,
		string agent,
		IReadOnlyList<AxisStatus> changes,
		IReadOnlyList<FailedScenario> failures,
		string? commit = null,
		string? runUrl = null,
		IReadOnlyDictionary<string, string>? scenarioUrls = null
	)
	{
		var sb = new StringBuilder();
		sb.Append("<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">\n");
		sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
		sb.Append("<meta name=\"color-scheme\" content=\"dark light\">\n");
		sb
			.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'sha256-")
			.Append(Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Style))))
			.Append("'\">\n");
		sb.Append("<title>").Append(E($"{suiteName}: what changed")).Append("</title>\n<style>").Append(Style).Append("</style></head>\n<body>\n");

		sb.Append("<header><div><h1>").Append(E(suiteName)).Append("</h1><p class=\"meta\">Agent <code>").Append(E(agent)).Append("</code>");
		if (commit is { Length: > 0 })
			sb.Append(" · commit <code>").Append(E(commit[..Math.Min(commit.Length, 12)])).Append("</code>");
		if (runUrl is { } url && url.StartsWith("https://", StringComparison.Ordinal))
			sb.Append(" · <a href=\"").Append(E(url)).Append("\" rel=\"noreferrer\">workflow run</a>");
		sb.Append("</p></div><div class=\"logo\" role=\"img\" aria-label=\"silk\">").Append(Logo).Append("</div></header>\n");

		var better = changes.SelectMany(a => a.Rows).Count(r => r.Direction == Direction.Better);
		var worse = changes.SelectMany(a => a.Rows).Count(r => r.Direction == Direction.Worse);
		List<string> parts = [];
		if (failures.Count > 0)
			parts.Add($"{failures.Count.ToString(CultureInfo.InvariantCulture)} {(failures.Count == 1 ? "scenario" : "scenarios")} failed");
		if (better > 0)
			parts.Add($"{better.ToString(CultureInfo.InvariantCulture)} got better");
		if (worse > 0)
			parts.Add($"{worse.ToString(CultureInfo.InvariantCulture)} got worse");
		sb.Append("<p class=\"lede\">").Append(E(string.Join(", ", parts))).Append(".</p>\n");

		if (failures.Count > 0)
		{
			sb.Append("<h2>Failures</h2>\n<section><table><thead><tr><th>Scenario</th><th class=\"n\">Trials failed</th><th>Why</th></tr></thead><tbody>\n");
			foreach (var f in failures)
			{
				sb
					.Append("<tr><td>")
					.Append(Scenario(f.Scenario, scenarioUrls))
					.Append("</td><td class=\"n down\">")
					.Append(f.Failed.ToString(CultureInfo.InvariantCulture))
					.Append('/')
					.Append(f.Trials.ToString(CultureInfo.InvariantCulture))
					.Append("</td><td>")
					.Append(E(f.Reason))
					.Append("</td></tr>\n");
			}

			sb.Append("</tbody></table></section>\n");
		}

		foreach (var group in Groups.Concat(changes.Select(i => i.Group)).Distinct(StringComparer.Ordinal))
		{
			var inGroup = changes.Where(i => i.Group == group).ToList();
			if (inGroup.Count == 0)
				continue;
			sb.Append("<h2>").Append(E(group)).Append("</h2>\n");
			foreach (var axis in inGroup)
				Table(sb, axis, scenarioUrls);
		}

		sb
			.Append("<footer><a href=\"https://silk.nullean.net/evaluate/\" rel=\"noreferrer\">Read how silk defines these axes</a>. ")
			.Append("Only what failed or changed is listed; what stayed the same is left out. ")
			.Append("This page has no script and makes no request.</footer>\n");
		sb.Append("</body></html>\n");
		return sb.ToString();
	}

	private static string Scenario(string name, IReadOnlyDictionary<string, string>? scenarioUrls)
	{
		// A name is the scenario's id, alone or followed by " [arm]".
		var id = name.Contains(" [", StringComparison.Ordinal) ? name[..name.IndexOf(" [", StringComparison.Ordinal)] : name;
		return scenarioUrls is not null && scenarioUrls.TryGetValue(id, out var url) && url.StartsWith("https://", StringComparison.Ordinal)
			? $"<a href=\"{E(url)}\" rel=\"noreferrer\" title=\"the scenario: prompt, checks and rubric\">{E(name)}</a>"
			: E(name);
	}

	private static void Table(StringBuilder sb, AxisStatus axis, IReadOnlyDictionary<string, string>? scenarioUrls)
	{
		sb
			.Append("<section><h3>")
			.Append(E(axis.Axis))
			.Append("</h3><p class=\"ask\">")
			.Append(E(axis.Question))
			.Append("</p><p class=\"headline\">")
			.Append(E(axis.Headline))
			.Append("</p>\n<table><thead><tr><th>")
			.Append(axis.Axis is "Outcome" or "Reliability" ? "Scenario" : "Measure")
			.Append("</th><th class=\"n\">Before</th><th class=\"n\">After</th><th class=\"n\">Change</th></tr></thead><tbody>\n");
		foreach (var row in axis.Rows)
		{
			sb.Append("<tr><td>").Append(axis.Axis is "Outcome" or "Reliability" ? Scenario(row.Name, scenarioUrls) : E(row.Name));
			foreach (var note in row.Notes ?? [])
				sb.Append("<sup>").Append(note.ToString(CultureInfo.InvariantCulture)).Append("</sup>");
			sb
				.Append("</td><td class=\"n\">")
				.Append(E(row.Before))
				.Append("</td><td class=\"n\">")
				.Append(E(row.After))
				.Append(row.Direction == Direction.Worse ? "</td><td class=\"n down\">▼ " : "</td><td class=\"n up\">▲ ")
				.Append(E(row.Change))
				.Append("</td></tr>\n");
		}

		sb.Append("</tbody></table>\n");
		if (axis.Notes.Count > 0)
		{
			sb.Append("<ol class=\"notes\">");
			foreach (var note in axis.Notes)
				sb.Append("<li>").Append(E(note)).Append("</li>");
			sb.Append("</ol>\n");
		}

		sb.Append("</section>\n");
	}

	private static string E(string text) => WebUtility.HtmlEncode(text);

	/// <summary>The lockup from <c>docs/images/brand/lockup.svg</c>, sized for the header.</summary>
	private const string Logo = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 276 96\" width=\"138\" height=\"48\" aria-hidden=\"true\"><defs>" +
		"<linearGradient id=\"mf\" x1=\"0\" y1=\".2\" x2=\"1\" y2=\".8\"><stop offset=\".44\" stop-color=\"#a78bfa\"/><stop offset=\".56\" stop-color=\"#6ee7b7\"/></linearGradient>" +
		"<radialGradient id=\"mg\" cx=\".18\" cy=\".12\" r=\"1.2\"><stop offset=\"0\" stop-color=\"#1e1a14\"/><stop offset=\".55\" stop-color=\"#12100c\"/><stop offset=\"1\" stop-color=\"#0b0a08\"/></radialGradient>" +
		"<linearGradient id=\"ma\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"0\"><stop offset=\"0\" stop-color=\"#a78bfa\"/><stop offset=\"1\" stop-color=\"#c4b5fd\"/></linearGradient></defs>" +
		"<rect width=\"96\" height=\"96\" rx=\"10\" fill=\"url(#mf)\"/><rect x=\"5\" y=\"5\" width=\"86\" height=\"86\" rx=\"5\" fill=\"url(#mg)\"/>" +
		"<g fill=\"none\" stroke-linecap=\"round\" stroke-width=\"7\"><path d=\"M20 23 C44 23 52 37 76 37\" stroke=\"url(#ma)\"/>" +
		"<path d=\"M20 41 C44 41 52 55 76 55\" stroke=\"#6ee7b7\" opacity=\".8\"/><path d=\"M20 59 C44 59 52 73 76 73\" stroke=\"#5a5144\"/></g>" +
		"<text x=\"112\" y=\"67\" font-family=\"'JetBrains Mono', ui-monospace, Menlo, monospace\" font-size=\"52\" font-weight=\"700\" fill=\"currentColor\">silk</text></svg>";

	/// <summary>The page's style: near-black with violet and mint as on the landing page, paper in a light theme; hairlines and type, no cards.</summary>
	private const string Style = ":root{--page:#0b0a08;--text:#efeae1;--muted:#a39b8d;--line:#2a2530;--accent:#a78bfa;--ok:#6ee7b7;--bad:#fb7185}" +
		"@media (prefers-color-scheme:light){:root{--page:#faf8f3;--text:#2a251d;--muted:#6b6558;--line:#ddd8cc;--accent:#5b3fc4;--ok:#0f7a55;--bad:#be123c}}" +
		"*{box-sizing:border-box}body{margin:0 auto;max-width:56rem;padding:2rem 1.25rem 3rem;background:var(--page);color:var(--text);font:15px/1.5 system-ui,-apple-system,'Segoe UI',sans-serif}" +
		"code{font-family:ui-monospace,'JetBrains Mono',SFMono-Regular,Menlo,monospace;font-size:.9em}a{color:var(--accent)}" +
		"header{display:flex;justify-content:space-between;align-items:flex-start;gap:1.5rem}.logo{color:var(--text);line-height:0;flex:none}" +
		"h1{margin:0;font-size:1.6rem;font-weight:650}.meta{margin:.25rem 0 0;color:var(--muted)}.lede{margin:1.5rem 0 0;color:var(--muted)}" +
		"h2{margin:2rem 0 0;padding-bottom:.3rem;border-bottom:1px solid var(--line);font-size:.8rem;font-weight:600;letter-spacing:.06em;text-transform:uppercase;color:var(--muted)}" +
		"section{margin:1.25rem 0 0}h3{display:inline;margin:0;font-size:1.05rem;font-weight:650}.ask{display:inline;margin:0 0 0 .6rem;color:var(--muted)}.headline{margin:.3rem 0 .4rem}" +
		"table{width:100%;table-layout:fixed;border-collapse:collapse;font-variant-numeric:tabular-nums}th,td{padding:.3rem .5rem .3rem 0;border-bottom:1px solid var(--line);text-align:left;vertical-align:top}" +
		"th{font-weight:500;font-size:.8rem;color:var(--muted)}.n{width:7.5rem;text-align:right;white-space:nowrap;padding-left:.75rem}.up{color:var(--ok)}.down{color:var(--bad)}sup{margin-left:.15rem;color:var(--muted)}" +
		".notes{margin:.4rem 0 0;padding-left:1.2rem;color:var(--muted);font-size:.85rem}footer{margin-top:2.5rem;padding-top:.8rem;border-top:1px solid var(--line);color:var(--muted);font-size:.8rem}" +
		"@media (max-width:36rem){header{flex-direction:column-reverse}}";
}
