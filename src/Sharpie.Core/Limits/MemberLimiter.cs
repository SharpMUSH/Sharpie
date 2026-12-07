namespace Sharpie.Core.Limits;

/// <summary>How many questions one member may ask in an hour and in a day.</summary>
public sealed record MemberLimits(int PerHour = 20, int PerDay = 100)
{
	public int PerHour { get; } = PerHour > 0 ? PerHour : throw new ArgumentOutOfRangeException(nameof(PerHour), "Allow at least one question an hour.");
	public int PerDay { get; } = PerDay > 0 ? PerDay : throw new ArgumentOutOfRangeException(nameof(PerDay), "Allow at least one question a day.");
}

/// <summary>
/// Counts each member's questions over the last hour and day. The limits are multiplied by
/// <paramref name="boost"/> (at least 1), which is how cheaper answers turn into more questions.
/// </summary>
public sealed class MemberLimiter(MemberLimits limits, TimeProvider time, Func<double>? boost = null)
{
	/// <summary>The limits in force now, after the boost.</summary>
	public MemberLimits Current
	{
		get
		{
			var factor = Math.Max(1, boost?.Invoke() ?? 1);
			return new MemberLimits((int)Math.Floor(limits.PerHour * factor), (int)Math.Floor(limits.PerDay * factor));
		}
	}

	private readonly Dictionary<ulong, Queue<DateTimeOffset>> asked = [];
	private readonly Lock gate = new();

	/// <summary>Records a question and returns null, or returns when the member may ask again.</summary>
	public DateTimeOffset? TryAsk(ulong member)
	{
		var now = time.GetUtcNow();
		var limits = Current;
		lock (gate)
		{
			if (!asked.TryGetValue(member, out var times))
			{
				asked[member] = times = new Queue<DateTimeOffset>();
			}

			while (times.Count > 0 && now - times.Peek() >= TimeSpan.FromDays(1))
			{
				times.Dequeue();
			}

			if (times.Count >= limits.PerDay)
			{
				return times.Peek() + TimeSpan.FromDays(1);
			}

			var lastHour = times.Where(t => now - t < TimeSpan.FromHours(1)).ToList();
			if (lastHour.Count >= limits.PerHour)
			{
				return lastHour[0] + TimeSpan.FromHours(1);
			}

			times.Enqueue(now);
			return null;
		}
	}
}
