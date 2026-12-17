using Sharpie.Core;

namespace Sharpie.Tests;

public class RepeatingTests
{
	/// <summary>Ticks a set number of times, then says to stop.</summary>
	private static Func<CancellationToken, ValueTask<bool>> Ticks(int count) => _ => ValueTask.FromResult(count-- > 0);

	[Test]
	public async Task ATimedOutRequestIsReportedAndTriedAgain()
	{
		var runs = 0;
		var failures = new List<Exception>();

		await Repeating.RunAsync(
			_ => ++runs == 1 ? throw new TaskCanceledException("timed out", new TimeoutException()) : Task.CompletedTask,
			Ticks(2),
			failures.Add,
			CancellationToken.None);

		await Assert.That(runs).IsEqualTo(3);
		await Assert.That(failures).Count().IsEqualTo(1);
		await Assert.That(failures[0]).IsTypeOf<TaskCanceledException>();
	}

	[Test]
	public async Task AFailureIsReportedAndTriedAgain()
	{
		var runs = 0;
		var failures = new List<Exception>();

		await Repeating.RunAsync(
			_ => ++runs < 3 ? throw new HttpRequestException("50013") : Task.CompletedTask,
			Ticks(2),
			failures.Add,
			CancellationToken.None);

		await Assert.That(runs).IsEqualTo(3);
		await Assert.That(failures).Count().IsEqualTo(2);
	}

	[Test]
	public async Task StoppingEndsTheLoopQuietly()
	{
		using var stopping = new CancellationTokenSource();
		var runs = 0;
		var failures = new List<Exception>();

		await Repeating.RunAsync(
			token =>
			{
				runs++;
				stopping.Cancel();
				token.ThrowIfCancellationRequested();
				return Task.CompletedTask;
			},
			Ticks(5),
			failures.Add,
			stopping.Token);

		await Assert.That(runs).IsEqualTo(1);
		await Assert.That(failures).IsEmpty();
	}

	[Test]
	public async Task StoppingWhileWaitingEndsTheLoopQuietly()
	{
		using var stopping = new CancellationTokenSource();
		var runs = 0;

		await Repeating.RunAsync(
			_ =>
			{
				runs++;
				return Task.CompletedTask;
			},
			token =>
			{
				stopping.Cancel();
				return ValueTask.FromCanceled<bool>(token);
			},
			_ => { },
			stopping.Token);

		await Assert.That(runs).IsEqualTo(1);
	}

	[Test]
	public async Task WorkThatStopsTheServiceRunsNoMore()
	{
		using var stopping = new CancellationTokenSource();
		var runs = 0;

		await Repeating.RunAsync(
			_ =>
			{
				runs++;
				stopping.Cancel();
				return Task.CompletedTask;
			},
			Ticks(5),
			_ => { },
			stopping.Token);

		await Assert.That(runs).IsEqualTo(1);
	}

	[Test]
	public async Task NothingRunsOnceTheServiceHasStopped()
	{
		var runs = 0;

		await Repeating.RunAsync(
			_ =>
			{
				runs++;
				return Task.CompletedTask;
			},
			Ticks(5),
			_ => { },
			new CancellationToken(canceled: true));

		await Assert.That(runs).IsEqualTo(0);
	}

	[Test]
	public async Task StoppingDuringATickThatStillFiresRunsNoMore()
	{
		using var stopping = new CancellationTokenSource();
		var runs = 0;

		await Repeating.RunAsync(
			_ =>
			{
				runs++;
				return Task.CompletedTask;
			},
			_ =>
			{
				stopping.Cancel();
				return ValueTask.FromResult(true);
			},
			_ => { },
			stopping.Token);

		await Assert.That(runs).IsEqualTo(1);
	}
}
