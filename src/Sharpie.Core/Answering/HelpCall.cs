using System.Text;
using System.Text.RegularExpressions;

namespace Sharpie.Core.Answering;

/// <summary>
/// <c>@help &lt;topic&gt;</c> typed in any channel: Sharpie answers there with what the help entry says, and how
/// it bears on what the channel is talking about.
/// </summary>
public static partial class HelpCall
{
	public const int MaxTopicCharacters = 100;

	/// <summary>How much of the channel's recent talk goes with the request.</summary>
	public const int ConversationCharacters = 6_000;

	/// <param name="Who">The name the author shows in the channel.</param>
	public sealed record Line(string Who, string Text);

	/// <summary>
	/// The topic of a message that starts with <c>@help</c>, or null for any other message. A bare <c>@help</c>
	/// asks for the <c>help</c> topic, as it does in the game.
	/// </summary>
	public static string? Topic(string message)
	{
		var match = Call().Match(message);
		if (!match.Success)
		{
			return null;
		}

		var topic = match.Groups["topic"].Value.ReplaceLineEndings(" ").Trim().Trim('`', '"', '\'').Trim();
		topic = topic.Length == 0 ? "help" : topic;
		return topic.Length > MaxTopicCharacters ? topic[..MaxTopicCharacters] : topic;
	}

	/// <summary>The newest messages, oldest first, that fit in <paramref name="maxCharacters"/>. Empty ones are skipped.</summary>
	public static string Conversation(IEnumerable<Line> oldestFirst, int maxCharacters = ConversationCharacters)
	{
		var lines = oldestFirst
			.Where(l => !string.IsNullOrWhiteSpace(l.Text))
			.Select(l => $"{l.Who}: {l.Text.Trim()}")
			.ToList();
		var kept = new List<string>();
		var length = 0;
		for (var i = lines.Count - 1; i >= 0 && length + lines[i].Length + (kept.Count == 0 ? 0 : 1) <= maxCharacters; i--)
		{
			length += lines[i].Length + (kept.Count == 0 ? 0 : 1);
			kept.Insert(0, lines[i]);
		}

		return string.Join('\n', kept);
	}

	/// <summary>The request for one call. <paramref name="entry"/> is the help page, when one has that topic.</summary>
	public static string Request(string topic, string? entry, string channel, string conversation, IReadOnlyList<string> facts)
	{
		var text = new StringBuilder();
		text.Append($"A member typed @help {topic} in #{channel}. Reply in that channel as the rules for @help say.\n\n");
		if (facts.Count > 0)
		{
			text.Append("<member_facts>\n").AppendJoin('\n', facts.Select(f => "- " + f)).Append("\n</member_facts>\n\n");
		}

		text.Append($"<help_call topic=\"{Attribute(topic)}\" channel=\"{Attribute(channel)}\">\n");
		text.Append(entry is null
			? $"No help topic is named \"{topic}\". Find what the member meant with search_docs.\n"
			: $"<help_entry>\n{entry.Trim()}\n</help_entry>\n");
		text.Append("<channel>\n").Append(conversation.Length == 0 ? "[No recent messages.]" : conversation).Append("\n</channel>\n");
		text.Append("</help_call>");
		return text.ToString();
	}

	private static string Attribute(string value) => value.Replace('"', '\'').ReplaceLineEndings(" ");

	[GeneratedRegex(@"^\s*@help(?:\s+(?<topic>.*))?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
	private static partial Regex Call();
}
