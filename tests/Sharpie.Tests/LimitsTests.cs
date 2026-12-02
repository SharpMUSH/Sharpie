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
		var cost = ModelPrices.For("claude-opus-5-5").Cost(input: 28_000, output: 2_000, cacheWrite5m: 0, cacheWrite1h: 0, cacheRead: 0);

		await Assert.That(cost).IsEqualTo(0.152m);
	}

	[Test]
	public async Task FacesNameTheSharpieEmojiPack()
	{
		await Assert.That(SharpieFace.Thinking.EmojiName()).IsEqualTo("sharpie_thinking");
		await Assert.That(SharpieFace.Sweat.EmojiName()).IsEqualTo("sharpie_sweat");
		await Assert.That(SharpieFace.Smug.EmojiNames()).IsEquivalentTo(["sharpie_smug", "sharpie_min_smug"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
		await Assert.That(Enum.GetValues<SharpieFace>().Select(f => f.Fallback()).Distinct().Count()).IsEqualTo(Enum.GetValues<SharpieFace>().Length);
	}

	[Test]
	[Arguments("sharpie_sleepy", true)]
	[Arguments("Sharpie Sleepy", true)]
	[Arguments("sharpie_min_sleepy", true)]
	[Arguments("Sleepy Sharpie", true)]
	[Arguments("sleepy_sharpie_min", false)]
	[Arguments("sleepy", false)]
	[Arguments("sharpie_sleepy_2", false)]
	public async Task StickersMatchTheMoodByName(string name, bool matches)
	{
		await Assert.That(SharpieFace.Sleepy.IsSticker(name)).IsEqualTo(matches);
	}

	[Test]
	public async Task CountsEveryAttemptOfAFallbackAtItsOwnModelsPrices()
	{
		var usage = System.Text.Json.JsonSerializer.Deserialize<Anthropic.Models.Beta.Messages.BetaUsage>("""
			{
			  "input_tokens": 1000000, "output_tokens": 0, "cache_creation_input_tokens": 0, "cache_read_input_tokens": 0,
			  "iterations": [
			    {"type": "message", "model": "claude-opus-5-5", "input_tokens": 1000, "output_tokens": 0, "cache_creation_input_tokens": 0, "cache_read_input_tokens": 0},
			    {"type": "fallback_message", "model": "claude-opus-4-8", "input_tokens": 1000000, "output_tokens": 0, "cache_creation_input_tokens": 0, "cache_read_input_tokens": 0}
			  ]
			}
			""")!;

		await Assert.That(Answerer.Cost("claude-opus-5-5", usage)).IsEqualTo(5.004m);
	}

	[Test]
	public async Task PricesHaikuHigherOverAHundredThousandPromptTokens()
	{
		var haiku = ModelPrices.For("claude-haiku-5-5");

		await Assert.That(haiku.Cost(100_000, 0, 0, 0, 0)).IsEqualTo(0.01m);
		await Assert.That(haiku.Cost(1_000, 0, 0, 0, 100_000)).IsEqualTo(0.0055m);
	}

	[Test]
	public async Task PricesAnHourOfCacheAtTwiceTheInput()
	{
		var opus = ModelPrices.For("claude-opus-5-5");

		await Assert.That(opus.Cost(0, 0, cacheWrite5m: 1_000_000, cacheWrite1h: 0, cacheRead: 0)).IsEqualTo(5m);
		await Assert.That(opus.Cost(0, 0, cacheWrite5m: 0, cacheWrite1h: 1_000_000, cacheRead: 0)).IsEqualTo(8m);
		await Assert.That(opus.Cost(0, 0, cacheWrite5m: 0, cacheWrite1h: 0, cacheRead: 1_000_000)).IsEqualTo(0.20m);
	}

	[Test]
	[Arguments(null, 1.0)]
	[Arguments("0.15", 1.0)]
	[Arguments("0.30", 1.0)]
	[Arguments("0.10", 1.5)]
	[Arguments("0.05", 3.0)]
	[Arguments("0.01", 3.0)]
	public async Task CheaperQuestionsRaiseTheLimitsUpToThreeTimes(string? cost, double factor)
	{
		var boost = new QuestionBoost(ReferenceCost: 0.15m, MaxBoost: 3);

		await Assert.That(boost.For(cost is null ? null : decimal.Parse(cost, System.Globalization.CultureInfo.InvariantCulture)))
			.IsEqualTo(factor).Within(0.0001);
	}

	[Test]
	public async Task BoostedLimiterAllowsMoreQuestions()
	{
		var time = new FakeTime(Start);
		var limiter = new MemberLimiter(new MemberLimits(PerHour: 5, PerDay: 20), time, () => 1.5);

		await Assert.That(limiter.Current).IsEqualTo(new MemberLimits(7, 30));
		for (var i = 0; i < 7; i++)
		{
			await Assert.That(limiter.TryAsk(1)).IsNull();
		}

		await Assert.That(limiter.TryAsk(1)).IsNotNull();
	}

	[Test]
	public async Task CostPerQuestionCountsAllSpendOverTheWeek()
	{
		var time = new FakeTime(Start);
		var log = new SharpieLog(TempFile(), time);
		for (var i = 0; i < 10; i++)
		{
			log.RecordSpend(0.08m);
			log.RecordAnswer((ulong)i, (ulong)i, "member", "question", "answer", null, 0.08m);
		}

		log.RecordSpend(0.20m); // keeping the cache warm

		await Assert.That(log.CostPerQuestionSince(Start - QuestionBoost.Window, minimum: 10)).IsEqualTo(0.10m);
		await Assert.That(log.CostPerQuestionSince(Start - QuestionBoost.Window, minimum: 11)).IsNull();
		await Assert.That(new QuestionBoost().From(log, time)).IsEqualTo(1.5).Within(0.0001);
	}

	private static string TempFile() => Path.Combine(Path.GetTempPath(), $"sharpie-log-{Guid.NewGuid():N}.db");
}
