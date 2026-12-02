namespace Sharpie.Core.Limits;

/// <summary>
/// Turns savings into questions. The per-member limits were set for answers costing
/// <see cref="ReferenceCost"/> each; when the last week's questions cost less than that on average
/// (keeping the cache warm included), the limits grow in proportion, up to <see cref="MaxBoost"/> times.
/// The monthly and daily spend limits still apply on top.
/// </summary>
public sealed record QuestionBoost(decimal ReferenceCost = 0.15m, double MaxBoost = 3, int MinimumQuestions = 10)
{
	public static readonly TimeSpan Window = TimeSpan.FromDays(7);

	/// <summary>The factor for an average cost per question; 1 when there is no average yet.</summary>
	public double For(decimal? costPerQuestion) =>
		costPerQuestion is > 0m and var cost
			? Math.Clamp((double)(ReferenceCost / cost), 1, MaxBoost)
			: 1;

	public double From(SharpieLog log, TimeProvider time) =>
		For(log.CostPerQuestionSince(time.GetUtcNow() - Window, MinimumQuestions));
}
