namespace Sharpie.Core.Answering;

/// <summary>
/// List prices in US dollars per million tokens. A cache write costs 1.25 times the input price when it
/// lives five minutes and twice the input price when it lives an hour.
/// </summary>
public sealed record ModelPrices(decimal Input, decimal Output, decimal CacheWrite5m, decimal CacheWrite1h, decimal CacheRead)
{
	/// <summary>Rates for a call whose prompt is over 100,000 tokens, for a model that charges more for one.</summary>
	public ModelPrices? LongPrompt { get; init; }

	public const long LongPromptTokens = 100_000;

	/// <summary>The models Sharpie can be configured with; any other is refused, since its spend could not be counted.</summary>
	public static IReadOnlyDictionary<string, ModelPrices> Known { get; } = new Dictionary<string, ModelPrices>
	{
		["claude-opus-5-5"] = new(4m, 20m, 5m, 8m, 0.20m),
		["claude-sonnet-5-5"] = new(2m, 10m, 2.5m, 4m, 0.10m),
		["claude-haiku-5-5"] = new(0.10m, 0.50m, 0.125m, 0.20m, 0.01m) { LongPrompt = new(0.50m, 2.50m, 0.625m, 1m, 0.05m) },
	};

	/// <summary>
	/// The models a server-side fallback can hand a declined request to. Their cache reads are priced at a
	/// tenth of input, the usual rate, which is above what these models are likely to charge.
	/// </summary>
	private static IReadOnlyDictionary<string, ModelPrices> FallbackModels { get; } = new Dictionary<string, ModelPrices>
	{
		["claude-opus-5"] = new(5m, 25m, 6.25m, 10m, 0.50m),
		["claude-opus-4-8"] = new(5m, 25m, 6.25m, 10m, 0.50m),
	};

	/// <summary>
	/// Prices for one attempt of a request: its own model's when Sharpie knows them, else the dearest of the
	/// configured model and the fallback models, so an unknown model never makes the spend look smaller.
	/// </summary>
	public static ModelPrices ForAttempt(string? model, string configured) =>
		(model is null ? null : Known.GetValueOrDefault(model) ?? FallbackModels.GetValueOrDefault(model))
		?? FallbackModels.Values.Append(For(configured)).MaxBy(p => p.Output)!;

	public static ModelPrices For(string model) =>
		Known.GetValueOrDefault(model)
		?? throw new ArgumentException($"Sharpie has no prices for {model}. Use one of: {string.Join(", ", Known.Keys)}.", nameof(model));

	/// <summary>What one call cost. The prompt is everything sent: uncached input, cache writes and cache reads.</summary>
	public decimal Cost(long input, long output, long cacheWrite5m, long cacheWrite1h, long cacheRead) =>
		LongPrompt is { } longer && input + cacheWrite5m + cacheWrite1h + cacheRead > LongPromptTokens
			? longer.Cost(input, output, cacheWrite5m, cacheWrite1h, cacheRead)
			: Rate(input, output, cacheWrite5m, cacheWrite1h, cacheRead);

	private decimal Rate(long input, long output, long cacheWrite5m, long cacheWrite1h, long cacheRead) =>
		(input * Input + output * Output + cacheWrite5m * CacheWrite5m + cacheWrite1h * CacheWrite1h + cacheRead * CacheRead) / 1_000_000m;
}
