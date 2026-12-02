namespace Sharpie.Core.Answering;

/// <summary>List prices in US dollars per million tokens.</summary>
public sealed record ModelPrices(decimal Input, decimal Output, decimal CacheWrite, decimal CacheRead)
{
	/// <summary>The models Sharpie can be configured with. A model not listed here is priced as Opus 5.5.</summary>
	public static IReadOnlyDictionary<string, ModelPrices> Known { get; } = new Dictionary<string, ModelPrices>
	{
		["claude-opus-5-5"] = new(4m, 20m, 5m, 0.20m),
		["claude-sonnet-5-5"] = new(2m, 10m, 2.5m, 0.10m),
		["claude-haiku-5-5"] = new(0.10m, 0.50m, 0.125m, 0.01m),
	};

	public static ModelPrices For(string model) => Known.GetValueOrDefault(model) ?? Known["claude-opus-5-5"];

	public decimal Cost(long input, long output, long cacheWrite, long cacheRead) =>
		(input * Input + output * Output + cacheWrite * CacheWrite + cacheRead * CacheRead) / 1_000_000m;
}
