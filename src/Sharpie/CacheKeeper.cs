using Anthropic.Exceptions;
using Microsoft.Extensions.Options;
using Sharpie.Core.Answering;
using Sharpie.Core.Limits;

namespace Sharpie;

/// <summary>
/// Keeps the shared prefix (instructions and docs map) in Claude's one-hour cache while the forum is quiet.
/// Five minutes before the entry would expire, if no question has renewed it, Sharpie sends a request that
/// only reads the cache. That read costs a twentieth of writing the prefix again for the next question.
/// </summary>
public sealed class CacheKeeper(
	Answerer answerer,
	IndexService index,
	SharpieLog log,
	IOptions<SharpieOptions> options,
	TimeProvider time,
	ILogger<CacheKeeper> logger) : BackgroundService
{
	/// <summary>The entry lives an hour from the start of the last request; renew it before then.</summary>
	public static readonly TimeSpan RenewAfter = TimeSpan.FromMinutes(55);

	protected override async Task ExecuteAsync(CancellationToken stopping)
	{
		if (!options.Value.KeepCacheWarm)
		{
			return;
		}

		await index.Ready.WaitAsync(stopping);
		using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
		while (await timer.WaitForNextTickAsync(stopping))
		{
			if (time.GetUtcNow() - answerer.LastRequestAt < RenewAfter
				|| log.OverLimit(new SpendLimits(options.Value.MonthlyLimitUsd, options.Value.DailyLimitUsd)))
			{
				continue;
			}

			try
			{
				log.RecordSpend(await answerer.KeepWarmAsync(stopping));
			}
			catch (AnthropicBadRequestException e)
			{
				logger.LogWarning(e, "Claude refused the keep-warm request; Sharpie stops keeping the cache warm until restarted");
				return;
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				// The failed request still started the clock, so this waits another 55 minutes before trying again.
				logger.LogWarning(e, "Keeping the cache warm failed");
			}
		}
	}
}
