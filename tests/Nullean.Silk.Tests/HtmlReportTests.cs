using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Nullean.Silk.Reporting;

namespace Nullean.Silk.Tests;

public partial class HtmlReportTests
{
	private const string Hostile = "<script>alert(1)</script> & \"quoted\"";

	private static AxisStatus Axis(
		string name = "Outcome",
		string group = "Execution",
		string headline = "1 scenario passes more often.",
		AxisRow[]? rows = null,
		string[]? notes = null
	) => new(group, name, "The question?", Direction.Better, headline, rows ?? [new AxisRow("a", "0/1", "1/1", "+100 pts", Direction.Better)], notes ?? []);

	private static string Page(
		IReadOnlyList<AxisStatus> changes,
		string suite = "my-suite",
		string? commit = null,
		string? runUrl = null,
		FailedScenario[]? failures = null
	) => HtmlReport.Render(suite, "claude", changes, failures ?? [], commit, runUrl);

	[Test]
	public void Scenarios_link_to_their_file_and_the_footer_to_the_axis_docs()
	{
		var rows = new[] { new AxisRow("says-it", "1/3", "0/3", "-33 pts", Direction.Worse), new AxisRow("<b>x", "1/3", "0/3", "-33 pts", Direction.Worse) };
		var page = HtmlReport.Render(
			"s",
			"claude",
			[Axis(rows: rows)],
			[new FailedScenario("says-it [with]", 3, 3, "r"), new FailedScenario("other", 1, 1, "r")],
			null,
			null,
			new Dictionary<string, string> { ["says-it"] = "https://github.com/o/r/blob/abc/evals/says-it.yaml", ["other"] = "javascript:alert(1)" }
		);

		page.Should().Contain("<a href=\"https://github.com/o/r/blob/abc/evals/says-it.yaml\"").And.Contain(">says-it [with]</a>").And.Contain(">says-it</a>");
		page.Should().NotContain("javascript:").And.NotContain("<b>x");
		page.Should().Contain("href=\"https://silk.nullean.net/evaluate/\"").And.Contain("Read how silk defines these axes");
	}

	[GeneratedRegex("<style>(.*?)</style>", RegexOptions.Singleline)]
	private static partial Regex StyleBlock();

	[Test]
	public void The_page_carries_the_logo_the_suite_and_each_axis_that_got_better()
	{
		var html = Page([Axis()]);

		html.Should().StartWith("<!doctype html>").And.Contain("aria-label=\"silk\"").And.Contain(">silk</text>");
		html.Should().Contain("<h1>my-suite</h1>").And.Contain("1 got better.");
		html.Should().Contain("<h3>Outcome</h3>").And.Contain("1 scenario passes more often.");
		html.Should().Contain("<code>claude</code>").And.Contain("what stayed the same is left out");
	}

	[Test]
	public void What_got_worse_is_a_red_row_and_what_failed_has_a_section_of_its_own_before_the_axes()
	{
		var worse = new AxisStatus(
			"Execution",
			"Outcome",
			"q",
			Direction.Mixed,
			"Some got better and some got worse.",
			[new AxisRow("down", "1/1", "0/1", "-100 pts", Direction.Worse), new AxisRow("up", "0/1", "1/1", "+100 pts", Direction.Better)],
			[]
		);

		var html = Page([worse], failures: [new FailedScenario("broken", 2, 3, "never called required tool 'echo/shout'")]);

		html.Should().Contain("<td class=\"n down\">▼ -100 pts</td>").And.Contain("<td class=\"n up\">▲ +100 pts</td>");
		html.Should().Contain("1 scenario failed, 1 got better, 1 got worse.");
		html
			.Should()
			.Contain("<h2>Failures</h2>")
			.And
			.Contain("<td>broken</td><td class=\"n down\">2/3</td><td>never called required tool &#39;echo/shout&#39;</td>");
		html.IndexOf("Failures", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("Execution", StringComparison.Ordinal));
	}

	[Test]
	public void No_failures_means_no_failures_section()
	{
		Page([Axis()]).Should().NotContain("Failures");
	}

	[Test]
	public void The_logo_is_on_the_right_of_the_title_and_there_are_no_cards_or_thick_borders()
	{
		var html = Page([Axis()]);

		html.IndexOf("<h1>", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("class=\"logo\"", StringComparison.Ordinal));
		html.Should().Contain("justify-content:space-between");
		var style = StyleBlock().Match(html).Groups[1].Value;
		style.Should().NotContain("border-left").And.NotContain("border-radius").And.NotContain("box-shadow");
	}

	[Test]
	public void Each_scenario_is_a_row_with_before_after_and_the_change_and_the_notes_sit_under_the_table()
	{
		var html = Page([
			Axis(
				rows: [new AxisRow("first", "0%", "100%", "+100 pts", Direction.Better, [1]), new AxisRow("second", "50%", "75%", "+25 pts", Direction.Better)],
				notes: ["p = 1. Fewer than 5 pairs: the test cannot reach significance."]
			)
		]);

		html.Should().Contain("<td>first<sup>1</sup></td><td class=\"n\">0%</td><td class=\"n\">100%</td><td class=\"n up\">▲ +100 pts</td>");
		html.Should().Contain("<td>second</td>").And.Contain("<th class=\"n\">Before</th>").And.Contain("<th>Scenario</th>");
		Page([Axis("Cost", "Value")]).Should().Contain("<th>Measure</th>").And.NotContain("<th>Scenario</th>");
		html.Should().Contain("<ol class=\"notes\"><li>p = 1. Fewer than 5 pairs: the test cannot reach significance.</li></ol>");
	}

	[Test]
	public void Axes_sit_under_their_question_in_the_order_of_the_docs_and_a_question_with_none_is_left_out()
	{
		var html = Page([Axis("Uplift", "Value"), Axis("Trigger", "Discovery"), Axis("Drift", "Durability"),]);

		html.IndexOf("Discovery", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("Value", StringComparison.Ordinal));
		html.IndexOf("Value", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("Durability", StringComparison.Ordinal));
		html.Should().NotContain("Execution").And.Contain("3 got better.");
	}

	[Test]
	public void Text_from_a_suite_or_a_run_is_encoded_and_the_page_has_no_script()
	{
		var html = Page(
			[
				new AxisStatus(
					Hostile,
					Hostile,
					Hostile,
					Direction.Better,
					Hostile,
					[new AxisRow(Hostile, Hostile, Hostile, Hostile, Direction.Better, [1])],
					[Hostile]
				)
			],
			suite: Hostile,
			commit: Hostile
		);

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
