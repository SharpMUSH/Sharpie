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
			? hostAndPath.StartsWith(allowed + "/", StringComparison.OrdinalIgnoreCase)
			: uri.Host.Equals(allowed, StringComparison.OrdinalIgnoreCase)
				|| uri.Host.EndsWith("." + allowed, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// Splits a reply into Discord messages at paragraph or line breaks. A code block cut in two is closed at
	/// the end of one part and opened again at the start of the next.
	/// </summary>
	public static IReadOnlyList<string> Split(string text, int limit = DiscordLimit)
	{
		var parts = new List<string>();
		var current = new StringBuilder();
		var fenceOpen = false;
		const string Reserve = "\n```";

		foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
		{
			var pieces = Chunk(line, limit - Reserve.Length * 2 - 1);
			foreach (var piece in pieces)
			{
				if (current.Length > 0 && current.Length + 1 + piece.Length + (fenceOpen ? Reserve.Length : 0) > limit)
				{
					if (fenceOpen)
					{
						current.Append(Reserve);
					}

					parts.Add(current.ToString().TrimEnd());
					current.Clear();
					if (fenceOpen)
					{
						current.Append("```\n");
					}
				}

				if (current.Length > 0 && !current.ToString().EndsWith('\n'))
				{
					current.Append('\n');
				}

				current.Append(piece);
			}

			if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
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

	[GeneratedRegex(@"https?://[^\s<>()\[\]`""']+", RegexOptions.IgnoreCase)]
	private static partial Regex Url();
}
