namespace Nullean.Silk.Scoring;

/// <summary>
/// What a skill costs the agent before it is used: its name and description, which an agent reads for every skill it has to decide
/// which to load. An estimate (four characters a token), not a measurement of any one agent, which list skills in their own way.
/// </summary>
public static class SkillFootprint
{
	/// <summary>The <c>name</c> and <c>description</c> in a SKILL.md's frontmatter; empty strings when there are none.</summary>
	/// <param name="skillMd">The text of the SKILL.md.</param>
	public static (string Name, string Description) ReadHeader(string skillMd)
	{
		var lines = skillMd.ReplaceLineEndings("\n").Split('\n');
		if (lines.Length == 0 || lines[0].Trim() != "---")
			return ("", "");
		string name = "", description = "";
		for (var i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
		{
			var line = lines[i];
			if (line.StartsWith("name:", StringComparison.Ordinal))
				name = Unquote(line["name:".Length..].Trim());
			else if (line.StartsWith("description:", StringComparison.Ordinal))
			{
				var value = line["description:".Length..].Trim();
				var block = value.Length > 0 && (value[0] is '>' or '|');
				List<string> parts = block || value.Length == 0 ? [] : [Unquote(value)];
				while (i + 1 < lines.Length && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0]))
					parts.Add(lines[++i].Trim());
				description = string.Join(' ', parts);
			}
		}

		return (name, description);
	}

	private static string Unquote(string value) =>
		value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')) ? value[1..^1] : value;

	/// <summary>An estimate of the tokens the listed skills' names and descriptions take. A folder without a SKILL.md counts nothing.</summary>
	/// <param name="skillFolders">Folders each holding a SKILL.md.</param>
	public static int EstimateTokens(IEnumerable<string> skillFolders)
	{
		var characters = 0;
		foreach (var folder in skillFolders)
		{
			var file = Path.Combine(folder, "SKILL.md");
			if (!File.Exists(file))
				continue;
			var (name, description) = ReadHeader(File.ReadAllText(file));
			characters += name.Length + description.Length + 2;
		}

		return (characters + 3) / 4;
	}
}
