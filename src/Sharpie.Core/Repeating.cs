namespace Sharpie.Core;

/// <summary>Runs background work again and again until the service stops.</summary>
public static class Repeating
{
	/// <summary>
	/// Runs <paramref name="work"/> now and again each time <paramref name="nextTick"/> says to, until it says to stop or
	/// <paramref name="stopping"/> is cancelled. A failure is handed to <paramref name="failed"/> and the work runs again
	/// at the next tick. That includes an <see cref="OperationCanceledException"/> while the service is still running,
	/// which is how <see cref="HttpClient"/> reports a request that timed out.
	/// </summary>
	public static async Task RunAsync(
		Func<CancellationToken, Task> work,
		Func<CancellationToken, ValueTask<bool>> nextTick,
		Action<Exception> failed,
		CancellationToken stopping)
	{
		try
		{
			while (!stopping.IsCancellationRequested)
			{
				try
				{
					await work(stopping);
				}
				catch (Exception e) when (!stopping.IsCancellationRequested)
				{
					failed(e);
				}

				if (stopping.IsCancellationRequested || !await nextTick(stopping))
				{
					return;
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
	}
}
