using System.Text;
using System.Text.RegularExpressions;

namespace Sharpie.Core.Answering;

/// <summary>
/// A call to Sharpie in an ordinary channel, outside the help forum, answered in that channel with its recent
/// talk as context: <c>@help &lt;topic&gt;</c> (or <c>/help</c>), or a mention of Sharpie.
/// </summary>
public static partial class ChannelCall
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
	public static string HelpRequest(string topic, string? entry, string channel, string conversation, IReadOnlyList<string> facts)
	{
		var text = new StringBuilder();
		text.Append($"A member typed @help {topic} in #{channel}. Reply in that channel as the rules for @help say.\n\n");
		AppendFacts(text, facts);
		text.Append($"<help_call topic=\"{Attribute(topic)}\" channel=\"{Attribute(channel)}\">\n");
		text.Append(entry is null
			? $"No help topic is named \"{topic}\". Find what the member meant with search_docs.\n"
			: $"<help_entry>\n{entry.Trim()}\n</help_entry>\n");
		text.Append("<channel>\n").Append(conversation.Length == 0 ? "[No recent messages.]" : conversation).Append("\n</channel>\n");
		text.Append("</help_call>");
		return text.ToString();
	}

	/// <summary>
	/// The request for a mention: the member's message, which may be empty, and the talk before it. Sharpie
	/// replies with their take on the conversation.
	/// </summary>
	public static string MentionRequest(string message, string channel, string conversation, IReadOnlyList<string> facts)
	{
		var text = new StringBuilder();
		text.Append($"A member mentioned you in #{channel}. Reply in that channel as the rules for mentions say.\n\n");
		AppendFacts(text, facts);
		text.Append($"<mention channel=\"{Attribute(channel)}\">\n");
		text.Append("<channel>\n").Append(conversation.Length == 0 ? "[No recent messages.]" : conversation).Append("\n</channel>\n");
		text.Append("<message>\n").Append(message.Trim().Length == 0 ? "[Only the mention, no words.]" : message.Trim()).Append("\n</message>\n");
		text.Append("</mention>");
		return text.ToString();
	}

	private static void AppendFacts(StringBuilder text, IReadOnlyList<string> facts)
	{
		if (facts.Count > 0)
		{
			text.Append("<member_facts>\n").AppendJoin('\n', facts.Select(f => "- " + f)).Append("\n</member_facts>\n\n");
		}
	}

	private static string Attribute(string value) => value.Replace('"', '\'').ReplaceLineEndings(" ");

	[GeneratedRegex(@"^\s*@help(?:\s+(?<topic>.*))?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
	private static partial Regex Call();
}
