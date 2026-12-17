using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Nullean.Silk.Reporting;

/// <summary>
/// What got better in a run, as one self-contained HTML page for a pull request artifact: the silk logo, then one card per axis that
/// improved (see <see cref="AxisReport"/>), under the question it belongs to. Nothing that is equal or worse is on the page, and there is no
/// page at all when nothing improved. The page has no script, no network request and no picture but the inline logo. Every piece of text from
/// a suite or a run is HTML-encoded, and a <c>Content-Security-Policy</c> in a <c>&lt;meta&gt;</c> allows nothing but the page's own style,
/// by SHA-256 of exactly that text, so a missed encoding still cannot run script.
/// </summary>
public static class HtmlReport
{
	private static readonly string[] Groups = ["Discovery", "Execution", "Value", "Durability"];

	/// <summary>The page for the axes that improved.</summary>
	/// <param name="suiteName">The suite's name.</param>
	/// <param name="agent">The agent that ran.</param>
	/// <param name="improvements">What got better; must not be empty.</param>
	/// <param name="commit">The commit the run tested, shown abbreviated, or null.</param>
	/// <param name="runUrl">The workflow run's page, linked only when it is an https URL, or null.</param>
	public static string Render(string suiteName, string agent, IReadOnlyList<AxisImprovement> improvements, string? commit = null, string? runUrl = null)
	{
		var sb = new StringBuilder();
		sb.Append("<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">\n");
		sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
		sb.Append("<meta name=\"color-scheme\" content=\"dark light\">\n");
		sb
			.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'sha256-")
			.Append(Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Style))))
			.Append("'\">\n");
		sb.Append("<title>").Append(E($"{suiteName}: what got better")).Append("</title>\n<style>").Append(Style).Append("</style></head>\n<body>\n");

		sb.Append("<header class=\"top\"><div class=\"logo\" role=\"img\" aria-label=\"silk\">").Append(Logo).Append("</div>");
		sb
			.Append("<div><h1>")
			.Append(E(suiteName))
			.Append("</h1><p class=\"meta\">what got better · agent ")
			.Append("<code>")
			.Append(E(agent))
			.Append("</code>");
		if (commit is { Length: > 0 })
			sb.Append(" · commit <code>").Append(E(commit[..Math.Min(commit.Length, 12)])).Append("</code>");
		if (runUrl is { } url && url.StartsWith("https://", StringComparison.Ordinal))
			sb.Append(" · <a href=\"").Append(E(url)).Append("\" rel=\"noreferrer\">workflow run</a>");
		sb.Append("</p></div></header>\n");

		sb
			.Append("<section class=\"summary\" aria-label=\"summary\"><div class=\"card ok\"><b>")
			.Append(improvements.Count.ToString(CultureInfo.InvariantCulture))
			.Append("</b><span>")
			.Append(improvements.Count == 1 ? "axis got better" : "axes got better")
			.Append("</span></div></section>\n");

		foreach (var group in Groups.Concat(improvements.Select(i => i.Group)).Distinct(StringComparer.Ordinal))
		{
			var inGroup = improvements.Where(i => i.Group == group).ToList();
			if (inGroup.Count == 0)
				continue;
			sb.Append("<h2 class=\"arm\">").Append(E(group)).Append("</h2>\n");
			foreach (var axis in inGroup)
			{
				sb
					.Append("<article class=\"scn ok\"><h3 class=\"axis\">")
					.Append(E(axis.Axis))
					.Append("</h3><p class=\"ask\">")
					.Append(E(axis.Question))
					.Append("</p><p class=\"headline\"><span class=\"mark\">▲</span> ")
					.Append(E(axis.Headline))
					.Append("</p>");
				if (axis.Details.Count > 0)
					sb.Append("<ul>").Append(string.Concat(axis.Details.Select(d => $"<li>{E(d)}</li>"))).Append("</ul>");
				sb.Append("</article>\n");
			}
		}

		sb
			.Append("<footer>Made by <a href=\"https://github.com/nullean/silk\" rel=\"noreferrer\">silk</a>. ")
			.Append("This page lists only what got better; failures and anything that got worse are in the job's results. ")
			.Append("It has no script and makes no request.</footer>\n");
		sb.Append("</body></html>\n");
		return sb.ToString();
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

	/// <summary>The page's style: the landing page's palette, near-black with violet and mint, and a paper counterpart for a light theme.</summary>
	private const string Style = ":root{--page:#0b0a08;--surface:#12100c;--sunken:#0f0d0a;--text:#efeae1;--muted:#a39b8d;--line:#1f1a2c;--accent:#a78bfa;--ok:#6ee7b7;--bad:#fb7185;--unk:#fbbf24}" +
		"@media (prefers-color-scheme:light){:root{--page:#faf8f3;--surface:#fff;--sunken:#f3efe6;--text:#2a251d;--muted:#6b6558;--line:#e4e0ee;--accent:#5b3fc4;--ok:#0f7a55;--bad:#be123c;--unk:#a16207}}" +
		"*{box-sizing:border-box}body{margin:0 auto;max-width:60rem;padding:1.5rem 1rem 3rem;background:var(--page);color:var(--text);font:15px/1.55 system-ui,-apple-system,'Segoe UI',sans-serif}" +
		"code,pre{font-family:ui-monospace,'JetBrains Mono',SFMono-Regular,Menlo,monospace;font-size:.88em}a{color:var(--accent)}" +
		".top{display:flex;gap:1.25rem;align-items:center;padding-bottom:1rem;border-bottom:1px solid var(--line)}.logo{color:var(--text);line-height:0}" +
		"h1{margin:0;font-size:1.5rem;letter-spacing:-.01em}.meta{margin:.15rem 0 0;color:var(--muted)}" +
		".summary{display:flex;gap:.75rem;flex-wrap:wrap;margin:1.25rem 0}.card{min-width:8rem;padding:.7rem 1rem;border:1px solid var(--line);border-radius:8px;background:var(--surface)}" +
		".card b{display:block;font-size:1.6rem;line-height:1.2}.card span{color:var(--muted);font-size:.85rem}.card.ok b{color:var(--ok)}.card.bad b{color:var(--bad)}" +
		"h2.arm{margin:1.75rem 0 .5rem;font-size:1.1rem}table{border-collapse:collapse;margin:.5rem 0 1rem;width:100%}th,td{padding:.35rem .6rem;border-bottom:1px solid var(--line);text-align:left}th{color:var(--muted);font-weight:500;font-size:.85rem}" +
		".scn{margin:.6rem 0;border:1px solid var(--line);border-left-width:4px;border-radius:8px;background:var(--surface)}.scn.ok{border-left-color:var(--ok)}.scn.bad{border-left-color:var(--bad)}" +
		"summary{cursor:pointer;padding:.65rem .9rem;font-weight:600}summary small{color:var(--muted);font-weight:400}.badge{display:inline-block;min-width:4.5rem;font-weight:700}.ok>summary .badge{color:var(--ok)}.bad>summary .badge{color:var(--bad)}" +
		".body{padding:.1rem .9rem .8rem}.row{display:grid;grid-template-columns:9rem 1fr;gap:.75rem;padding:.45rem 0;border-top:1px solid var(--line)}.row h3{margin:0;color:var(--muted);font-size:.8rem;font-weight:500;text-transform:uppercase;letter-spacing:.04em}" +
		"@media (max-width:40rem){.row{grid-template-columns:1fr;gap:.2rem}}pre{margin:0;padding:.6rem .75rem;background:var(--sunken);border-radius:6px;white-space:pre-wrap;overflow-wrap:anywhere}" +
		".chip{display:inline-block;margin:0 .35rem .25rem 0;padding:.05rem .45rem;border:1px solid var(--line);border-radius:999px;background:var(--sunken)}.neg{color:var(--bad)}ul{margin:0;padding-left:1.1rem}" +
		".criteria{list-style:none;padding:0}.criteria li{margin:.2rem 0}.mark{display:inline-block;width:1.2rem;font-weight:700}li.ok .mark{color:var(--ok)}li.bad .mark{color:var(--bad)}li.unk .mark{color:var(--unk)}" +
		"blockquote{margin:.25rem 0 .4rem 1.2rem;padding:.1rem .7rem;border-left:3px solid var(--line);color:var(--muted)}.turn{margin-bottom:.6rem}.turn p{margin:.2rem 0}" +
		".scn{padding:.2rem 1rem .7rem}.axis{margin:.6rem 0 0;font-size:1.05rem}.ask{margin:.1rem 0 .5rem;color:var(--muted);font-size:.9rem}.headline{margin:.2rem 0;font-weight:600}.headline .mark{color:var(--ok)}" +
		"footer{margin-top:2rem;color:var(--muted);font-size:.8rem}";
}
