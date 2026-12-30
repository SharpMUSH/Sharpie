using Sharpie.Core.Announcements;

namespace Sharpie.Tests;

public class AnnouncementTests
{
	private readonly List<string> _done = [];

	private Task<string> Post(string text, int index)
	{
		_done.Add($"post {index} {text}");
		return Task.FromResult(text);
	}

	private Task Publish(string message)
	{
		_done.Add($"publish {message}");
		return Task.CompletedTask;
	}

	[Test]
	public async Task EveryMessageIsPostedWhileAPublishWaits()
	{
		var allowed = new TaskCompletionSource();
		var running = Announcement.PostAsync(["a", "b", "c"], Post, _ => allowed.Task, (_, _) => { }, CancellationToken.None);

		await Assert.That(_done).IsEquivalentTo(["post 0 a", "post 1 b", "post 2 c"]);
		await Assert.That(running.IsCompleted).IsFalse();

		allowed.SetResult();
		await running;
	}

	[Test]
	public async Task MessagesArePublishedInOrderAfterTheLastIsPosted()
	{
		await Announcement.PostAsync(["a", "b"], Post, Publish, (_, _) => { }, CancellationToken.None);

		await Assert.That(string.Join(", ", _done)).IsEqualTo("post 0 a, post 1 b, publish a, publish b");
	}

	[Test]
	public async Task AFailedPublishIsReportedAndEndsThePublishing()
	{
		var failed = new List<int>();
		await Announcement.PostAsync(
			["a", "b", "c"],
			Post,
			message => message == "b" ? Task.FromException(new InvalidOperationException()) : Publish(message),
			(index, _) => failed.Add(index),
			CancellationToken.None);

		await Assert.That(string.Join(", ", _done)).IsEqualTo("post 0 a, post 1 b, post 2 c, publish a");
		await Assert.That(string.Join(", ", failed)).IsEqualTo("1");
	}

	[Test]
	public async Task AChannelWithoutFollowersOnlyGetsThePosts()
	{
		await Announcement.PostAsync(["a", "b"], Post, null, (_, _) => { }, CancellationToken.None);

		await Assert.That(string.Join(", ", _done)).IsEqualTo("post 0 a, post 1 b");
	}

	[Test]
	public async Task StoppingEndsThePublishingWithoutReportingAFailure()
	{
		using var stopping = new CancellationTokenSource();
		var failed = new List<int>();

		await Assert.That(async () => await Announcement.PostAsync(
			["a", "b"],
			Post,
			_ =>
			{
				stopping.Cancel();
				return Task.FromCanceled(stopping.Token);
			},
			(index, _) => failed.Add(index),
			stopping.Token)).Throws<OperationCanceledException>();

		await Assert.That(failed).IsEmpty();
	}
}
