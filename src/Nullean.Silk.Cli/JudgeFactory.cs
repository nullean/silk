using Nullean.Silk.Agents.ClaudeCode;
using Nullean.Silk.Judging;

namespace Nullean.Silk.Cli;

/// <summary>Builds the judge a command line asked for.</summary>
internal static class JudgeFactory
{
	private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };

	/// <summary>
	/// The chat model that plays the simulated user, from the same backend as the judge. <paramref name="model"/> (the suite's
	/// <c>simulator.model</c>) wins over the judge's own.
	/// </summary>
	/// <param name="choice">The judge choice, which also picks the backend.</param>
	/// <param name="model">The simulator's model, or null to use the judge's.</param>
	/// <param name="maxTokens">The most tokens in one simulated message.</param>
	/// <param name="getEnvironmentVariable">Where credentials come from.</param>
	/// <exception cref="InvalidOperationException">The choice is unknown or a credential is missing.</exception>
	public static IChatClient CreateChat(JudgeChoice choice, string? model, int maxTokens, Func<string, string?> getEnvironmentVariable)
	{
		switch (choice.Kind)
		{
			case "cli":
				return new ClaudeCliChat(model ?? choice.Model);
			case "anthropic":
				{
					var key = getEnvironmentVariable("ANTHROPIC_API_KEY");
					if (string.IsNullOrEmpty(key))
						throw new InvalidOperationException("the simulated user needs ANTHROPIC_API_KEY in the environment (--judge anthropic).");
					return new AnthropicChat(
						Http,
						key,
						model ?? choice.Model ?? "claude-sonnet-5-5",
						getEnvironmentVariable("ANTHROPIC_BASE_URL") ?? "https://api.anthropic.com",
						maxTokens: maxTokens
					);
				}
			case "openai":
				{
					var name = model ?? choice.Model ??
						throw new InvalidOperationException("the openai simulated user needs simulator.model in the suite or --judge-model.");
					var key = getEnvironmentVariable("OPENAI_API_KEY");
					if (string.IsNullOrEmpty(key) && getEnvironmentVariable("OPENAI_BASE_URL") is null)
						throw new InvalidOperationException(
							"the simulated user needs OPENAI_API_KEY (or OPENAI_BASE_URL for a local endpoint that takes none)."
						);
					return new OpenAiChat(
						Http,
						string.IsNullOrEmpty(key) ? null : key,
						name,
						getEnvironmentVariable("OPENAI_BASE_URL") ?? "https://api.openai.com/v1",
						maxTokens
					);
				}
			default:
				throw new InvalidOperationException($"unknown judge '{choice.Kind}': use cli, anthropic or openai.");
		}
	}

	/// <summary>The judge for <paramref name="choice"/>, wrapped in a cache when one was asked for.</summary>
	/// <param name="choice">What was asked for.</param>
	/// <param name="getEnvironmentVariable">Where credentials come from; they are never taken from the command line.</param>
	/// <exception cref="InvalidOperationException">The choice is unknown or a credential is missing.</exception>
	public static IJudge Create(JudgeChoice choice, Func<string, string?> getEnvironmentVariable)
	{
		IJudge judge;
		string id;
		switch (choice.Kind)
		{
			case "cli":
				judge = new ClaudeCliJudge();
				id = "cli";
				break;
			case "anthropic":
				{
					var key = getEnvironmentVariable("ANTHROPIC_API_KEY");
					if (string.IsNullOrEmpty(key))
						throw new InvalidOperationException("the anthropic judge needs ANTHROPIC_API_KEY in the environment.");
					var model = choice.Model ?? "claude-sonnet-5-5";
					judge = new ChatJudge(new AnthropicChat(Http, key, model, getEnvironmentVariable("ANTHROPIC_BASE_URL") ?? "https://api.anthropic.com"));
					id = "anthropic:" + model;
					break;
				}
			case "openai":
				{
					if (choice.Model is null)
						throw new InvalidOperationException("the openai judge needs --judge-model.");
					var baseUrl = getEnvironmentVariable("OPENAI_BASE_URL") ?? "https://api.openai.com/v1";
					var key = getEnvironmentVariable("OPENAI_API_KEY");
					if (string.IsNullOrEmpty(key) && getEnvironmentVariable("OPENAI_BASE_URL") is null)
						throw new InvalidOperationException("the openai judge needs OPENAI_API_KEY (or OPENAI_BASE_URL for a local endpoint that takes none).");
					judge = new ChatJudge(new OpenAiChat(Http, string.IsNullOrEmpty(key) ? null : key, choice.Model, baseUrl));
					id = "openai:" + choice.Model + "@" + baseUrl;
					break;
				}
			default:
				throw new InvalidOperationException($"unknown judge '{choice.Kind}': use cli, anthropic or openai.");
		}

		return choice.CacheDirectory is null ? judge : new CachedJudge(judge, id, choice.CacheDirectory);
	}
}
