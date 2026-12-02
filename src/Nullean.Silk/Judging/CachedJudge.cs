using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Judging;

/// <summary>
/// Remembers verdicts on disk so re-grading a saved run with an unchanged judge costs nothing. The key is a hash of the judge's
/// identity and the exact prompt it would be shown, so changing the model, the rubric, the prompt wording or the transcript
/// asks again. Only a verdict the judge actually ruled on is kept: a failed call is never cached.
/// </summary>
/// <param name="inner">The judge that does the grading on a miss.</param>
/// <param name="judgeId">Names the judge and its model, part of the key (for example <c>anthropic:claude-sonnet-5-5</c>).</param>
/// <param name="directory">Where entries are kept, one JSON file per key.</param>
public sealed class CachedJudge(IJudge inner, string judgeId, string directory) : IJudge
{
	/// <summary>Bump when the verdict file's shape changes, so old entries are ignored.</summary>
	private const string FormatVersion = "1";

	/// <summary>How many verdicts came from the cache.</summary>
	public int Hits { get; private set; }

	/// <inheritdoc />
	public async Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken)
	{
		var key = Key(judgeId, JudgeFormat.BuildPrompt(request, transcript));
		var path = Path.Combine(directory, key + ".json");
		if (TryRead(path, request) is { } cached)
		{
			Hits++;
			return cached;
		}

		var verdict = await inner.GradeAsync(request, transcript, cancellationToken).ConfigureAwait(false);
		if (verdict.Criteria is { Count: > 0 })
		{
			try
			{
				Directory.CreateDirectory(directory);
				var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				File.WriteAllText(temporary, Write(verdict));
				File.Move(temporary, path, overwrite: true);
			}
			catch (IOException)
			{
				// an unwritable cache only costs a repeat call
			}
		}

		return verdict;
	}

	/// <summary>The cache key for a judge and a prompt.</summary>
	/// <param name="judgeId">The judge's identity.</param>
	/// <param name="prompt">The full prompt the judge is shown.</param>
	public static string Key(string judgeId, string prompt) =>
		Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormatVersion + "\n" + judgeId + "\n" + prompt)));

	private static string Write(Verdict verdict) =>
		new JsonObject
		{
			["pass"] = verdict.Pass,
			["reasons"] = verdict.Reasons,
			["criteria"] = new JsonArray([
				.. verdict.Criteria!.Select(
					c =>
						(JsonNode)new JsonObject
						{
							["number"] = c.Number,
							["criterion"] = c.Criterion,
							["outcome"] = c.Outcome.ToString(),
							["evidence"] = c.Evidence,
							["evidenceFound"] = c.EvidenceFound,
						}
				)
			]),
		}.ToJsonString();

	private static Verdict? TryRead(string path, JudgeRequest request)
	{
		try
		{
			if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root || root["criteria"] is not JsonArray list)
				return null;
			List<CriterionResult> criteria = [];
			foreach (var item in list)
			{
				if (item is not JsonObject o || !Enum.TryParse<CriterionOutcome>(o["outcome"]?.GetValue<string>(), out var outcome))
					return null;
				criteria.Add(
					new CriterionResult(
						o["number"]!.GetValue<int>(),
						o["criterion"]!.GetValue<string>(),
						outcome,
						o["evidence"]!.GetValue<string>(),
						o["evidenceFound"]!.GetValue<bool>()
					)
				);
			}

			return criteria.Count == request.Criteria.Count ? new Verdict(root["pass"]!.GetValue<bool>(), root["reasons"]!.GetValue<string>(), criteria) : null;
		}
		catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or NullReferenceException or FormatException)
		{
			return null; // a damaged entry is a miss
		}
	}
}
