namespace Nullean.Silk.Scoring;

/// <summary>What a model costs per million tokens, in US dollars.</summary>
/// <param name="Input">Input tokens that were not served from the cache.</param>
/// <param name="CachedInput">Input tokens served from the cache.</param>
/// <param name="Output">Output tokens.</param>
/// <param name="CacheWriteFactor">What writing to the cache costs, as a multiple of <paramref name="Input"/>.</param>
public sealed record ModelPrice(double Input, double CachedInput, double Output, double CacheWriteFactor = 1.25);

/// <summary>
/// A price table pinned in source, for agents that report tokens and no cost (Codex, Cursor). A cost computed from it is an
/// <b>estimate</b>, labelled so everywhere it is shown: list prices change, a plan may bill differently, and an agent's token counts
/// are its own. A model with no entry has no estimate, and a cost check on it fails with that reason rather than passing unchecked.
/// </summary>
public static class ModelPrices
{
	/// <summary>Where the figures were read and when. Update both with the table.</summary>
	public const string Source =
		"developers.openai.com/api/docs/models/gpt-5.6-sol, gpt-5.6-terra and gpt-5.6-luna, standard short-context rates, read 2026-12-18";

	/// <summary>A prompt longer than this many input tokens is billed at <see cref="LongInputFactor"/> and <see cref="LongOutputFactor"/> for the whole request.</summary>
	public const long LongPromptTokens = 272_000;

	/// <summary>The multiple of the input rate for a long prompt.</summary>
	public const double LongInputFactor = 2.0;

	/// <summary>The multiple of the output rate for a long prompt.</summary>
	public const double LongOutputFactor = 1.5;

	private static readonly Dictionary<string, ModelPrice> Table = new(StringComparer.OrdinalIgnoreCase)
	{
		["gpt-5.6-sol"] = new(5.00, 0.50, 30.00),
		["gpt-5.6-terra"] = new(2.00, 0.20, 12.00),
		["gpt-5.6-luna"] = new(0.20, 0.02, 1.20),
	};

	/// <summary>The models that have a price.</summary>
	public static IReadOnlyCollection<string> Models => [.. Table.Keys.Order(StringComparer.Ordinal)];

	/// <summary>The price of a model, or null when the table has none. A provider prefix (<c>openai/</c>) and a bracketed option suffix are ignored.</summary>
	/// <param name="model">The model as the agent or the suite names it.</param>
	public static ModelPrice? Find(string? model)
	{
		if (string.IsNullOrWhiteSpace(model))
			return null;
		var name = model.Trim();
		var slash = name.LastIndexOf('/');
		if (slash >= 0)
			name = name[(slash + 1)..];
		var bracket = name.IndexOf('[', StringComparison.Ordinal);
		if (bracket >= 0)
			name = name[..bracket];
		return Table.GetValueOrDefault(name);
	}

	/// <summary>
	/// The estimated cost of one request, or null when the model has no price.
	/// </summary>
	/// <param name="model">The model.</param>
	/// <param name="input">Input tokens not served from the cache.</param>
	/// <param name="cached">Input tokens served from the cache.</param>
	/// <param name="output">Output tokens.</param>
	/// <param name="cacheWrite">Input tokens written to the cache.</param>
	public static double? Estimate(string? model, long input, long cached, long output, long cacheWrite = 0)
	{
		if (Find(model) is not { } price)
			return null;
		var longPrompt = input + cached + cacheWrite > LongPromptTokens;
		var inputFactor = longPrompt ? LongInputFactor : 1.0;
		var outputFactor = longPrompt ? LongOutputFactor : 1.0;
		var inputCost = input * price.Input;
		var cachedCost = cached * price.CachedInput;
		var writeCost = cacheWrite * price.Input * price.CacheWriteFactor;
		var outputCost = output * price.Output * outputFactor;
		var dollars = ((inputCost + cachedCost + writeCost) * inputFactor) + outputCost;
		return dollars / 1_000_000.0;
	}

	/// <summary>Why a run has no cost, worded for a check's message: the agent reports none and silk has no price for the model it ran.</summary>
	public static string WhyNoEstimate =>
		$"the agent does not report a cost, and silk can only estimate one for a named model with a price (--agent-model; priced: {string.Join(", ", Models)})";
}
