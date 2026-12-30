namespace Sharpie.Core.Announcements;

/// <summary>Puts an announcement of several messages in a channel and publishes it to the servers that follow it.</summary>
public static class Announcement
{
	/// <summary>
	/// Posts every message in order, then publishes them in the same order. Discord publishes at most 10 messages an
	/// hour from one channel and a publish waits until it may go, so the channel gets the whole announcement before
	/// the first one is published.
	/// </summary>
	/// <param name="messages">The texts to post.</param>
	/// <param name="post">Posts the text at an index and gives back the posted message.</param>
	/// <param name="publish">Publishes a posted message, or null in a channel that has no followers.</param>
	/// <param name="publishFailed">Told the index of the message that failed to publish; the later ones are not tried.</param>
	/// <param name="stopping">Ends the publishing when the service stops.</param>
	public static async Task PostAsync<TMessage>(
		IReadOnlyList<string> messages,
		Func<string, int, Task<TMessage>> post,
		Func<TMessage, Task>? publish,
		Action<int, Exception> publishFailed,
		CancellationToken stopping)
	{
		var posted = new List<TMessage>(messages.Count);
		for (var i = 0; i < messages.Count; i++)
		{
			posted.Add(await post(messages[i], i));
		}

		if (publish is null)
		{
			return;
		}

		for (var i = 0; i < posted.Count; i++)
		{
			stopping.ThrowIfCancellationRequested();
			try
			{
				await publish(posted[i]);
			}
			catch (Exception e) when (!stopping.IsCancellationRequested)
			{
				publishFailed(i, e);
				return;
			}
		}
	}
}
