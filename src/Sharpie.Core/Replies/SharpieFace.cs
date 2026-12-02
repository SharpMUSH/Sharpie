namespace Sharpie.Core.Replies;

/// <summary>
/// Sharpie's moods. Each is a custom emoji from the Sharpie pack (SharpMUSH's
/// <c>assets/branding/sharpie/discord</c>), found on the server by name, with a standard emoji for a
/// server that has not uploaded it.
/// </summary>
public enum SharpieFace
{
	/// <summary>Searching and reading the docs.</summary>
	Thinking,

	/// <summary>A long question: several rounds of reading, or more than twenty seconds.</summary>
	Sweat,

	/// <summary>Answered.</summary>
	Happy,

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

	public static string Fallback(this SharpieFace face) => face switch
	{
		SharpieFace.Thinking => "🤔",
		SharpieFace.Sweat => "😅",
		SharpieFace.Happy => "😊",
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
