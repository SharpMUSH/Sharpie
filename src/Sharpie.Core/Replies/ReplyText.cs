using System.Text;
using System.Text.RegularExpressions;

namespace Sharpie.Core.Replies;

/// <summary>Makes a reply safe to post: links only to SharpMUSH's own sites, and Discord's message size.</summary>
public static partial class ReplyText
{
	public const int DiscordLimit = 2000;

	public static IReadOnlyList<string> AllowedHosts { get; } =
	[
		"sharpmush.com", "mush.sharpmush.com", "mu-index.com", "github.com/SharpMUSH",
	];

	/// <summary>Replaces every link that does not point at an allowed site with a note that it was removed.</summary>
	public static string RemoveForeignLinks(string text) =>
		Url().Replace(text, match => IsAllowed(match.Value) ? match.Value : "[link removed]");

	public static bool IsAllowed(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
		{
			return false;
		}

		var hostAndPath = uri.Host + uri.AbsolutePath;
		return AllowedHosts.Any(allowed => allowed.Contains('/')
			? hostAndPath.TrimEnd('/').Equals(allowed, StringComparison.OrdinalIgnoreCase)
				|| hostAndPath.StartsWith(allowed + "/", StringComparison.OrdinalIgnoreCase)
			: uri.Host.Equals(allowed, StringComparison.OrdinalIgnoreCase)
				|| uri.Host.EndsWith("." + allowed, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// Escapes the backticks in kaomoji such as (・`ω´・), outside code blocks. Discord reads a bare backtick as
	/// the start of inline code, which swallows the rest of the line up to the next one. A kaomoji is taken to
	/// be a short parenthesised run on one line with a character outside ASCII in it, so softcode like
	/// <c>u(me/FN`X)</c> is left alone.
	/// </summary>
	public static string EscapeKaomoji(string text)
	{
		var lines = text.Replace("\r\n", "\n").Split('\n');
		var fenceOpen = false;
		for (var i = 0; i < lines.Length; i++)
		{
			if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
			{
				fenceOpen = !fenceOpen;
			}
			else if (!fenceOpen)
			{
				lines[i] = Kaomoji().Replace(lines[i], match => UnescapedBacktick().Replace(match.Value, "\\`"));
			}
		}

		return string.Join('\n', lines);
	}

	/// <summary>
	/// Splits a reply into Discord messages at paragraph or line breaks. A code block cut in two is closed at
	/// the end of one part and opened again at the start of the next.
	/// </summary>
	public static IReadOnlyList<string> Split(string text, int limit = DiscordLimit)
	{
		const string Close = "\n```";
		var parts = new List<string>();
		var current = new StringBuilder();
		var hasLines = false;
		var fenceOpen = false;

		foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
		{
			var isFence = line.TrimStart().StartsWith("```", StringComparison.Ordinal);
			// A line that opens a block, or any line inside one, must leave room to close it.
			var reserve = fenceOpen || isFence ? Close.Length : 0;
			foreach (var piece in Chunk(line, limit - Close.Length * 2 - 1))
			{
				if (hasLines && current.Length + 1 + piece.Length + reserve > limit)
				{
					if (fenceOpen)
					{
						current.Append(Close);
					}

					parts.Add(current.ToString().TrimEnd());
					current.Clear();
					hasLines = false;
					if (fenceOpen)
					{
						current.Append("```");
						hasLines = true;
					}
				}

				if (hasLines)
				{
					current.Append('\n');
				}

				current.Append(piece);
				hasLines = true;
			}

			if (isFence)
			{
				fenceOpen = !fenceOpen;
			}
		}

		if (current.ToString().Trim().Length > 0)
		{
			parts.Add(current.ToString().TrimEnd());
		}

		return parts;
	}

	private static IEnumerable<string> Chunk(string line, int size)
	{
		if (line.Length <= size)
		{
			yield return line;
			yield break;
		}

		for (var i = 0; i < line.Length; i += size)
		{
			yield return line.Substring(i, Math.Min(size, line.Length - i));
		}
	}

	[GeneratedRegex(@"\((?=[^()\n]*[^\x00-\x7F])[^()\n]{1,24}\)")]
	private static partial Regex Kaomoji();

	[GeneratedRegex(@"(?<!\\)`")]
	private static partial Regex UnescapedBacktick();

	[GeneratedRegex(@"https?://[^\s<>()\[\]`""']+", RegexOptions.IgnoreCase)]
	private static partial Regex Url();
}
