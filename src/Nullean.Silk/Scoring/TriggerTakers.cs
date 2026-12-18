using System.Globalization;

namespace Nullean.Silk.Scoring;

/// <summary>
/// For a suite that gives an agent several skills: of the prompts meant for each skill, how many it got, and when it did not, which
/// skill (or none) took the prompt instead. Also counts the prompts each skill loaded for that were not meant for it.
/// </summary>
public sealed class TriggerTakers
{
	private sealed class Row
	{
		public int Expected;
		public int Loaded;
		public int Alone; // missed, and no skill loaded at all
		public Dictionary<string, int> TakenBy { get; } = [];
		public int Strayed; // loaded for a prompt meant for another skill, or for none
	}

	private readonly Dictionary<string, Row> _rows = [];

	/// <summary>Starts with a row for each skill the suite gives the agent.</summary>
	public TriggerTakers(IEnumerable<string> skills)
	{
		foreach (var s in skills)
			_rows[s] = new Row();
	}

	/// <summary>Records one trial. <paramref name="expected"/> is the skill the prompt was for, or <c>none</c>.</summary>
	public void Add(string expected, IReadOnlyCollection<string> activated)
	{
		var none = string.Equals(expected, "none", StringComparison.OrdinalIgnoreCase);
		if (!none)
		{
			var row = Get(expected);
			row.Expected++;
			if (activated.Contains(expected))
				row.Loaded++;
			else if (activated.Count == 0)
				row.Alone++;
			else
				foreach (var taker in activated)
					row.TakenBy[taker] = row.TakenBy.GetValueOrDefault(taker) + 1;
		}

		foreach (var a in activated)
			if (!string.Equals(a, expected, StringComparison.Ordinal))
				Get(a).Strayed++;
	}

	private Row Get(string skill)
	{
		if (!_rows.TryGetValue(skill, out var row))
			_rows[skill] = row = new Row();
		return row;
	}

	/// <summary>True when the suite has more than one skill, which is when who took a prompt is a question.</summary>
	public bool HasSeveralSkills => _rows.Count > 1;

	/// <summary>One line per skill, for the report.</summary>
	public IEnumerable<string> Lines()
	{
		var width = _rows.Keys.Max(k => k.Length);
		foreach (var (skill, row) in _rows.OrderBy(r => r.Key, StringComparer.Ordinal))
		{
			var line = string.Create(
				CultureInfo.InvariantCulture,
				$"{skill.PadRight(width)}  loaded for {row.Loaded}/{row.Expected}{(row.Expected == 0 ? "" : $" ({(double)row.Loaded / row.Expected:0%})")} of its prompts"
			);
			var lost = new List<string>();
			foreach (var (taker, n) in row.TakenBy.OrderBy(r => r.Key, StringComparer.Ordinal))
				lost.Add($"taken by {taker} ({n})");
			if (row.Alone > 0)
				lost.Add($"no skill loaded ({row.Alone})");
			if (lost.Count > 0)
				line += "; " + string.Join(", ", lost);
			if (row.Strayed > 0)
				line += string.Create(CultureInfo.InvariantCulture, $"; loaded for {row.Strayed} prompt(s) meant for others");
			yield return line;
		}
	}
}
