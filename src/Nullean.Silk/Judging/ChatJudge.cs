using Nullean.Silk.Transcripts;

namespace Nullean.Silk.Judging;

/// <summary>
/// Grades with a model reached over an API (<see cref="IChatClient"/>), using the same prompt and the same parsing as every other
/// judge. A failure to reach the model, a refusal or a truncated answer is a failed verdict with the reason, never a pass.
/// </summary>
public sealed class ChatJudge(IChatClient chat) : IJudge
{
	private const string System =
		"You are a strict evaluator of an AI agent's work. Follow the instructions in the user message exactly and answer only in the requested format.";

	/// <inheritdoc />
	public async Task<Verdict> GradeAsync(JudgeRequest request, Transcript transcript, CancellationToken cancellationToken)
	{
		string answer;
		try
		{
			answer = await chat.CompleteAsync(System, JudgeFormat.BuildPrompt(request, transcript), cancellationToken).ConfigureAwait(false);
		}
		catch (Exception e) when (e is HttpRequestException or JudgeFormatException or JudgeRefusalException or JudgeTruncatedException)
		{
			return new Verdict(false, $"the judge ({chat.Model}) did not give a usable answer: {e.Message}");
		}

		return JudgeFormat.ParseVerdict(answer, request, transcript);
	}
}
