using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Nullean.Silk.Reporting;

namespace Nullean.Silk.Tests;

public partial class HtmlReportTests
{
	private const string Hostile = "<script>alert(1)</script> & \"quoted\"";

	private static AxisImprovement Axis(
		string name = "Outcome",
		string group = "Execution",
		string headline = "1 scenario passes more often.",
		params string[] details
	) => new(group, name, "The question?", headline, details);

	private static string Page(IReadOnlyList<AxisImprovement> improvements, string suite = "my-suite", string? commit = null, string? runUrl = null) =>
		HtmlReport.Render(suite, "claude", improvements, commit, runUrl);

	[GeneratedRegex("<style>(.*?)</style>", RegexOptions.Singleline)]
	private static partial Regex StyleBlock();

	[Test]
	public void The_page_carries_the_logo_the_suite_and_each_axis_that_got_better()
	{
		var html = Page([Axis(details: "a: 0/1 → 1/1 passed.")]);

		html.Should().StartWith("<!doctype html>").And.Contain("aria-label=\"silk\"").And.Contain(">silk</text>");
		html.Should().Contain("<h1>my-suite</h1>").And.Contain("<b>1</b><span>axis got better</span>");
		html.Should().Contain("<h3 class=\"axis\">Outcome</h3>").And.Contain("1 scenario passes more often.").And.Contain("<li>a: 0/1 → 1/1 passed.</li>");
		html.Should().Contain("<code>claude</code>").And.Contain("only what got better");
	}

	[Test]
	public void Axes_sit_under_their_question_in_the_order_of_the_docs_and_a_question_with_none_is_left_out()
	{
		var html = Page([Axis("Uplift", "Value"), Axis("Trigger", "Discovery"), Axis("Drift", "Durability"),]);

		html.IndexOf("Discovery", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("Value", StringComparison.Ordinal));
		html.IndexOf("Value", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("Durability", StringComparison.Ordinal));
		html.Should().NotContain("Execution").And.Contain("axes got better").And.Contain("<b>3</b>");
	}

	[Test]
	public void Text_from_a_suite_or_a_run_is_encoded_and_the_page_has_no_script()
	{
		var html = Page([new AxisImprovement(Hostile, Hostile, Hostile, Hostile, [Hostile])], suite: Hostile, commit: Hostile);

		html.Should().NotContain("<script").And.NotContain("alert(1)</script>").And.NotContain("onerror");
		html.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &quot;quoted&quot;");
		Regex.Matches(html, "&lt;script&gt;").Count.Should().BeGreaterThan(4);
	}

	[Test]
	public void The_policy_allows_exactly_the_pages_own_style_and_nothing_else()
	{
		var html = Page([Axis()]);

		var style = StyleBlock().Match(html).Groups[1].Value;
		var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(style)));
		html.Should().Contain($"default-src 'none'; style-src 'sha256-{hash}'");
		html.Should().NotContain("unsafe-inline").And.NotContain("href=\"http:").And.NotContain("src=").And.NotContain("url(http");
	}

	[Test]
	public void The_run_link_is_only_ever_https_and_the_commit_is_abbreviated()
	{
		var https = Page([Axis()], commit: "0123456789abcdef0123", runUrl: "https://github.com/o/r/actions/runs/1");
		https.Should().Contain("href=\"https://github.com/o/r/actions/runs/1\"").And.Contain("<code>0123456789ab</code>");

		Page([Axis()], runUrl: "javascript:alert(1)").Should().NotContain("javascript:").And.NotContain("workflow run");
	}
}
