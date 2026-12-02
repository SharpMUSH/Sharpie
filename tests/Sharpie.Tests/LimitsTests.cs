using Sharpie.Core.Answering;
using Sharpie.Core.Limits;
using Sharpie.Core.Replies;

namespace Sharpie.Tests;

public class LimitsTests
{
	private static readonly DateTimeOffset Start = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

	[Test]
	public async Task MemberLimiterAllowsFiveAnHour()
	{
		var time = new FakeTime(Start);
		var limiter = new MemberLimiter(new MemberLimits(PerHour: 5, PerDay: 20), time);

		for (var i = 0; i < 5; i++)
		{
			await Assert.That(limiter.TryAsk(1)).IsNull();
		}

		await Assert.That(limiter.TryAsk(1)).IsEqualTo(Start + TimeSpan.FromHours(1));
		await Assert.That(limiter.TryAsk(2)).IsNull();

		time.Advance(TimeSpan.FromHours(1));
		await Assert.That(limiter.TryAsk(1)).IsNull();
	}

	[Test]
	public async Task MemberLimiterAllowsTwentyADay()
	{
		var time = new FakeTime(Start);
		var limiter = new MemberLimiter(new MemberLimits(PerHour: 5, PerDay: 20), time);

		for (var hour = 0; hour < 4; hour++)
		{
			for (var i = 0; i < 5; i++)
			{
				await Assert.That(limiter.TryAsk(1)).IsNull();
			}

			time.Advance(TimeSpan.FromHours(1));
		}

		await Assert.That(limiter.TryAsk(1)).IsEqualTo(Start + TimeSpan.FromDays(1));
	}

	[Test]
	public async Task SpendLimitsCountTheMonthAndTheDay()
	{
		var time = new FakeTime(Start);
		var log = new SharpieLog(TempFile(), time);
		var limits = new SpendLimits(Monthly: 150m, Daily: 15m);

		log.RecordSpend(14.99m);
		await Assert.That(log.OverLimit(limits)).IsFalse();
		log.RecordSpend(0.02m);
		await Assert.That(log.OverLimit(limits)).IsTrue();

		time.Advance(TimeSpan.FromDays(1));
		await Assert.That(log.OverLimit(limits)).IsFalse();

		for (var day = 0; day < 10; day++)
		{
			log.RecordSpend(14.99m);
			time.Advance(TimeSpan.FromDays(1));
		}

		await Assert.That(log.OverLimit(limits)).IsTrue();
		time.Advance(TimeSpan.FromDays(31));
		await Assert.That(log.OverLimit(limits)).IsFalse();
	}

	[Test]
	public async Task LogKeepsAnswersForReviewThenPurges()
	{
		var time = new FakeTime(Start);
		var log = new SharpieLog(TempFile(), time);

		log.RecordAnswer(10, 100, "ana", "q1", "a1", null, 0.1m);
		log.RecordAnswer(11, 101, "bo", "q2", "a2", "not in the docs", 0.1m);
		log.RecordAnswer(12, 102, "cy", "q3", "a3", null, 0.1m);
		log.SetVerdict(100, "wrong");
		log.SetVerdict(102, "solved");

		var review = log.NeedingReview(Start - TimeSpan.FromDays(7));
		await Assert.That(review.Select(r => r.Question).ToList()).IsEquivalentTo(["q1", "q2"]);

		time.Advance(TimeSpan.FromDays(31));
		log.Purge(TimeSpan.FromDays(30));
		await Assert.That(log.NeedingReview(Start - TimeSpan.FromDays(7))).IsEmpty();
	}

	[Test]
	public async Task LogRemembersWhoAskedInPostsSharpieOpened()
	{
		var log = new SharpieLog(TempFile(), new FakeTime(Start));

		log.RecordAsker(42, 7);

		await Assert.That(log.AskerOf(42)).IsEqualTo(7UL);
		await Assert.That(log.AskerOf(43)).IsNull();
	}

	[Test]
	public async Task PricesOpusAtListPrice()
	{
		var cost = ModelPrices.For("claude-opus-5-5").Cost(input: 28_000, output: 2_000, cacheWrite: 0, cacheRead: 0);

		await Assert.That(cost).IsEqualTo(0.152m);
	}

	[Test]
	public async Task FacesNameTheSharpieEmojiPack()
	{
		await Assert.That(SharpieFace.Thinking.EmojiName()).IsEqualTo("sharpie_thinking");
		await Assert.That(SharpieFace.Sweat.EmojiName()).IsEqualTo("sharpie_sweat");
		await Assert.That(SharpieFace.Happy.EmojiNames()).IsEquivalentTo(["sharpie_happy", "sharpie_min_happy"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
		await Assert.That(Enum.GetValues<SharpieFace>().Select(f => f.Fallback()).Distinct().Count()).IsEqualTo(Enum.GetValues<SharpieFace>().Length);
	}

	[Test]
	[Arguments("sharpie_sleepy", true)]
	[Arguments("Sharpie Sleepy", true)]
	[Arguments("sharpie_min_sleepy", true)]
	[Arguments("sleepy", false)]
	[Arguments("sharpie_sleepy_2", false)]
	public async Task StickersMatchTheMoodByName(string name, bool matches)
	{
		await Assert.That(SharpieFace.Sleepy.IsSticker(name)).IsEqualTo(matches);
	}

	private static string TempFile() => Path.Combine(Path.GetTempPath(), $"sharpie-log-{Guid.NewGuid():N}.db");
}
