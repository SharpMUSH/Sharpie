using System.Text;
using System.Text.Json;
using Sharpie.Core.Replies;
using Sharpie.Core.Search;

namespace Sharpie.Core.Answering;

/// <summary>The tools Sharpie may call. Two read the public docs, one corrects their last answer, one asks for a person.</summary>
public sealed class DocsTools(DocsIndex index)
{
	public const string Search = "search_docs";
	public const string Read = "read_page";
	public const string HandOver = "hand_over";
	public const string EditAnswer = "edit_answer";

	/// <summary>The longest corrected answer that still fits in the one Discord message it replaces.</summary>
	public const int MaxEditCharacters = 1900;

	/// <summary>The result of one tool call, and whether it was a call for a person.</summary>
	public sealed record Outcome(string Text, bool IsError = false, string? HandOverReason = null, string? PageRead = null,
		string? EditedAnswer = null);

	public Outcome Run(string name, IReadOnlyDictionary<string, JsonElement> input) => name switch
	{
		Search => RunSearch(Text(input, "query")),
		Read => RunRead(Text(input, "url")),
		HandOver => new Outcome("A Helper has been called. Now write your short reply to the member.",
			HandOverReason: Text(input, "reason") is { Length: > 0 } reason ? reason : "No reason given."),
		EditAnswer => RunEdit(Text(input, "text")),
		_ => new Outcome($"There is no tool named {name}.", IsError: true),
	};

	private Outcome RunSearch(string query)
	{
		if (query.Length == 0)
		{
			return new Outcome("Give a query to search for.", IsError: true);
		}

		var hits = index.Search(query);
		if (hits.Count == 0)
		{
			return new Outcome("No page matched. Try other words, or call hand_over if the docs do not cover this.");
		}

		var text = new StringBuilder();
		foreach (var hit in hits)
		{
			text.Append("- ").Append(hit.Title);
			if (hit.Heading.Length > 0 && hit.Heading != hit.Title)
			{
				text.Append(" › ").Append(hit.Heading);
			}

			text.Append('\n').Append("  ").Append(hit.Url).Append('\n');
			if (hit.HelpTopic is { } topic)
			{
				text.Append("  In game: help ").Append(topic).Append('\n');
			}

			text.Append("  ").Append(hit.Snippet.ReplaceLineEndings(" ")).Append('\n');
		}

		return new Outcome(text.ToString());
	}

	/// <summary>
	/// Takes the corrected answer, or says why it cannot be posted so Sharpie can call again. The wording is
	/// checked here because an edit skips the rewrite a final reply gets.
	/// </summary>
	private static Outcome RunEdit(string text)
	{
		text = ReplyText.EscapeKaomoji(text);
		if (text.Length == 0)
		{
			return new Outcome("Give the whole corrected answer as text.", IsError: true);
		}

		if (text.Length > MaxEditCharacters)
		{
			return new Outcome($"The corrected answer must fit in one message: under {MaxEditCharacters} characters. Shorten it and call again.", IsError: true);
		}

		if (WritingCheck.Find(text) is { Count: > 0 } found)
		{
			return new Outcome(WritingCheck.RewriteRequest(found) + " Then call edit_answer again with it.", IsError: true);
		}

		return new Outcome("Your earlier answer will be replaced with this text. Now write one short line for the member saying what you corrected. Do not repeat the answer.",
			EditedAnswer: text);
	}

	private Outcome RunRead(string url) =>
		index.ReadPage(url) is { } page
			? new Outcome(page, PageRead: url.Split('#')[0])
			: new Outcome($"No page has the address {url}. Use an address search_docs gave you.", IsError: true);

	private static string Text(IReadOnlyDictionary<string, JsonElement> input, string key) =>
		input.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
}
