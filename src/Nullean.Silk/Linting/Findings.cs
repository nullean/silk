namespace Nullean.Silk.Linting;

/// <summary>How serious a finding is.</summary>
public enum LintSeverity
{
	/// <summary>The skill or server breaks its specification or cannot work. Fails the run.</summary>
	Error,

	/// <summary>Legal, but likely to hurt discovery or use. Fails the run only with <c>--strict</c>.</summary>
	Warning,

	/// <summary>Worth knowing. Never fails the run.</summary>
	Note,
}

/// <summary>One thing wrong, or worth knowing, about a skill or a server.</summary>
/// <param name="Rule">The rule's id, such as <c>skill/name-invalid</c>.</param>
/// <param name="Severity">How serious it is.</param>
/// <param name="Subject">What it is about: <c>skill silk-canary</c>, <c>server echo, tool shout</c>.</param>
/// <param name="Message">What is wrong and, where there is one, the fix.</param>
/// <param name="File">The file it is in, as given to silk (made relative to the repository when reported), or null.</param>
/// <param name="Line">The 1-based line in <paramref name="File"/>.</param>
/// <param name="Judged">True when a model's ruling produced it rather than a rule silk checks itself.</param>
public sealed record LintFinding(string Rule, LintSeverity Severity, string Subject, string Message, string? File = null, int Line = 1, bool Judged = false);

/// <summary>Everything lint learned about one skill or one server: what was checked and what it found.</summary>
/// <param name="Kind"><c>skill</c> or <c>server</c>.</param>
/// <param name="Name">The skill's folder name or the server's name.</param>
/// <param name="Path">The skill's folder, or the suite file that declares the server.</param>
/// <param name="Findings">Every finding, deterministic first.</param>
/// <param name="Checked">How many things were checked: 1 for a skill, the tool count for a server.</param>
/// <param name="EstimatedTokens">A server's tool definitions, or a skill's name and description, as an estimate; null when not measured.</param>
/// <param name="Unreachable">Why a server could not be inspected, or null.</param>
public sealed record LintSubject(
	string Kind,
	string Name,
	string? Path,
	IReadOnlyList<LintFinding> Findings,
	int Checked,
	int? EstimatedTokens,
	string? Unreachable = null
)
{
	/// <summary>Whether this subject has a finding at <paramref name="severity"/> or worse.</summary>
	/// <param name="severity">The lowest severity that counts.</param>
	public bool Has(LintSeverity severity) => Unreachable is not null || Findings.Any(f => f.Severity <= severity);
}

/// <summary>A rule's description, for SARIF and the docs.</summary>
/// <param name="Id">The rule's id.</param>
/// <param name="Title">A few words.</param>
/// <param name="Description">What it checks and where the rule comes from.</param>
/// <param name="Severity">The severity it is reported at.</param>
public sealed record LintRule(string Id, string Title, string Description, LintSeverity Severity);

/// <summary>Every rule silk lint checks itself, in the order a report lists them.</summary>
public static class LintRules
{
	/// <summary>A server that could not be inspected.</summary>
	public const string Unreachable = "server/unreachable";

	/// <summary>Rules about a skill's folder.</summary>
	public static IReadOnlyList<LintRule> Skill { get; } =
	[
		new("skill/missing-skill-md", "No SKILL.md", "A skill is a folder with a SKILL.md at its top (agentskills.io specification).", LintSeverity.Error),
		new("skill/frontmatter-missing", "No frontmatter", "SKILL.md must begin with YAML frontmatter between two --- lines.", LintSeverity.Error),
		new("skill/frontmatter-invalid", "Frontmatter is not valid YAML", "The text between the --- lines must be a YAML mapping.", LintSeverity.Error),
		new("skill/name-missing", "No name", "The name field is required.", LintSeverity.Error),
		new(
			"skill/name-invalid",
			"Name is not valid",
			"1 to 64 characters; lowercase letters, digits and single hyphens; not starting or ending with a hyphen (agentskills.io). Claude's guidance adds: no XML tags, and not the reserved words anthropic or claude.",
			LintSeverity.Error
		),
		new("skill/name-mismatch", "Name differs from the folder", "The name must match the skill's folder name (agentskills.io).", LintSeverity.Error),
		new("skill/description-missing", "No description", "The description field is required and must not be empty.", LintSeverity.Error),
		new(
			"skill/description-too-long",
			"Description over 1024 characters",
			"The description holds at most 1024 characters (agentskills.io).",
			LintSeverity.Error
		),
		new("skill/description-xml", "Description holds XML tags", "Claude's guidance: the description cannot contain XML tags.", LintSeverity.Error),
		new(
			"skill/description-short",
			"Description is very short",
			"Under 40 characters rarely says both what the skill does and when to use it. The limit is silk's own choice, not the specification's.",
			LintSeverity.Warning
		),
		new(
			"skill/compatibility-too-long",
			"Compatibility over 500 characters",
			"The compatibility field holds at most 500 characters (agentskills.io).",
			LintSeverity.Error
		),
		new(
			"skill/reference-missing",
			"A referenced file does not exist",
			"A relative link or a references/, scripts/ or assets/ path in SKILL.md names a file that is not there.",
			LintSeverity.Error
		),
		new(
			"skill/reference-outside",
			"A reference leaves the skill's folder",
			"A relative path in SKILL.md points outside the skill's folder, where it will not ship.",
			LintSeverity.Error
		),
		new(
			"skill/body-long",
			"SKILL.md is over 500 lines",
			"agentskills.io and Claude's guidance both ask for a SKILL.md under 500 lines, with detail in referenced files.",
			LintSeverity.Warning
		),
		new(
			"skill/windows-path",
			"A Windows-style path",
			"Claude's guidance: use forward slashes; a backslash path breaks on other systems.",
			LintSeverity.Warning
		),
		new(
			"skill/spec",
			"A criterion of the skill specification is not met",
			"Ruled on by a model against the specification rubric, with a quote silk verifies (silk lint --judge).",
			LintSeverity.Error
		),
	];

	/// <summary>Rules about a server's tool list.</summary>
	public static IReadOnlyList<LintRule> Server { get; } =
	[
		new(Unreachable, "The server could not be inspected", "silk could not start the server, reach it or read its tool list.", LintSeverity.Error),
		new("server/no-tools", "The server lists no tools", "A server with no tools gives an agent nothing to call.", LintSeverity.Warning),
		new(
			"server/definition-size",
			"The tool definitions are large",
			"The estimated tokens of every tool definition together are over the limit given with --max-definition-tokens.",
			LintSeverity.Error
		),
		new("tool/name-missing", "A tool has no name", "Every tool needs a name.", LintSeverity.Error),
		new(
			"tool/name-invalid",
			"A tool name uses characters or length outside the specification",
			"MCP 2025-11-25: 1 to 128 characters of A-Z, a-z, 0-9, underscore, hyphen and dot.",
			LintSeverity.Error
		),
		new(
			"tool/name-portable",
			"A tool name that some agents reject",
			"Over 64 characters, or a dot: allowed by MCP, but some model APIs accept only [a-zA-Z0-9_-]{1,64} for a tool name.",
			LintSeverity.Warning
		),
		new("tool/duplicate-name", "Two tools share a name", "Tool names must be unique within a server.", LintSeverity.Error),
		new("tool/description-missing", "A tool has no description", "An agent chooses a tool from its description.", LintSeverity.Warning),
		new(
			"tool/annotations-missing",
			"A tool says neither readOnlyHint nor destructiveHint",
			"Annotations tell a client which tools are safe to run without asking; clients must still treat them as untrusted.",
			LintSeverity.Warning
		),
		new("tool/schema-missing", "A tool has no inputSchema", "MCP requires an inputSchema that is a JSON Schema object.", LintSeverity.Error),
		new(
			"tool/schema-invalid",
			"A tool's inputSchema is not valid",
			"The schema must be an object of type object, with properties an object and required a list of property names.",
			LintSeverity.Error
		),
		new("tool/property-undescribed", "A parameter has no description", "An agent fills arguments from their descriptions.", LintSeverity.Note),
	];

	/// <summary>All rules, for SARIF.</summary>
	public static IReadOnlyList<LintRule> All { get; } = [.. Skill, .. Server];
}
