namespace Sharpie.Core.Answering;

/// <summary>How far Sharpie has got with a question, for the reaction the asker sees.</summary>
public enum AnswerStage
{
	Searching,
	ThinkingHard,
}

/// <summary>What Sharpie said, and what it cost.</summary>
/// <param name="Text">The reply to post. Empty when nothing usable came back.</param>
/// <param name="HandOverReason">Set when Sharpie asked for a person.</param>
/// <param name="CostUsd">What the model calls for this answer cost, at list price.</param>
/// <param name="EditedAnswer">
/// Set when Sharpie corrected their last answer in the post: the text that replaces it. <paramref name="Text"/> is
/// then the short note that says what changed.
/// </param>
public sealed record Answer(string Text, string? HandOverReason, decimal CostUsd, IReadOnlyList<string> PagesRead, string? EditedAnswer = null)
{
	public bool HandedOver => HandOverReason is not null;

	/// <summary>Facts the asker stated about their own game, for Sharpie to keep for their later questions.</summary>
	public IReadOnlyList<string> Remembered { get; init; } = [];
}
