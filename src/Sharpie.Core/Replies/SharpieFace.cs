namespace Sharpie.Core.Replies;

/// <summary>
/// Sharpie's moods. Each is a custom emoji from one of the Sharpie packs in SharpMUSH's
/// <c>assets/branding/sharpie</c> (<c>discord</c>, else <c>discord-minimal</c>), found on the server by
/// name, with a standard emoji for a server that has uploaded neither.
/// </summary>
public enum SharpieFace
{
	/// <summary>Searching and reading the docs.</summary>
	Thinking,

	/// <summary>A long question: several rounds of reading, or more than twenty seconds.</summary>
	Sweat,

	/// <summary>Answered.</summary>
	Smug,

	/// <summary>The asker pressed Solved.</summary>
	Sparkle,

	/// <summary>Handed to a person.</summary>
	Confused,

	/// <summary>The asker gave an answer a thumbs-down.</summary>
	Sad,

	/// <summary>Offline, or over the spend limit.</summary>
	Sleepy,

	/// <summary>The member has asked too many questions for now.</summary>
	Annoyed,
}

public static class SharpieFaces
{
	public static string EmojiName(this SharpieFace face) => $"sharpie_{face.ToString().ToLowerInvariant()}";

	/// <summary>The custom emoji names for this mood, in the order they are looked for.</summary>
	public static IReadOnlyList<string> EmojiNames(this SharpieFace face) =>
		[face.EmojiName(), $"sharpie_min_{face.ToString().ToLowerInvariant()}"];

	/// <summary>
	/// Whether a server sticker shows this mood: its name, letters and digits only and ignoring case, is
	/// <c>sharpie</c> or <c>sharpie min</c> followed by the mood, or the mood followed by <c>sharpie</c>
	/// (<c>sharpie_sleepy</c>, <c>Sharpie Sleepy</c>, <c>sharpie_min_sleepy</c>, <c>Sleepy Sharpie</c>).
	/// </summary>
	public static bool IsSticker(this SharpieFace face, string stickerName)
	{
		var letters = new string(stickerName.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
		var mood = face.ToString().ToLowerInvariant();
		return letters == $"sharpie{mood}" || letters == $"sharpiemin{mood}" || letters == $"{mood}sharpie";
	}

	public static string Fallback(this SharpieFace face) => face switch
	{
		SharpieFace.Thinking => "🤔",
		SharpieFace.Sweat => "😅",
		SharpieFace.Smug => "😏",
		SharpieFace.Sparkle => "✨",
		SharpieFace.Confused => "🙋",
		SharpieFace.Sad => "😢",
		SharpieFace.Sleepy => "😴",
		SharpieFace.Annoyed => "⏳",
		_ => "🤔",
	};

	/// <summary>The moods that stand for work in progress, cleared when Sharpie finishes.</summary>
	public static IReadOnlyList<SharpieFace> Working { get; } = [SharpieFace.Thinking, SharpieFace.Sweat];
}
