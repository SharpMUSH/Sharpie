using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sharpie.Core.Replies;

namespace Sharpie.Core.Announcements;

/// <summary>A published GitHub Release of SharpMUSH, as the releases API lists it.</summary>
public sealed record Release(string Tag, string Url, bool Prerelease, bool Draft, DateTimeOffset? PublishedAt)
{
	/// <summary>The engine version a <c>vX.Y.Z</c> tag names, without the v.</summary>
	public string Version => Tag[1..];
}

/// <summary>
/// Turns a SharpMUSH release into Discord messages: a heading with the version, the number of entries under each
/// changelog heading and the release's address, then the release's whole CHANGELOG.md section, split at line
/// breaks into as many messages as it takes.
/// </summary>
public static partial class ReleaseNotes
{
	/// <summary>Where Sharpie reads releases from: the public API, which needs no token.</summary>
	public const string ReleasesApi = "https://api.github.com/repos/SharpMUSH/SharpMUSH/releases?per_page=30";

	/// <summary>The CHANGELOG.md a release was tagged with.</summary>
	public static string ChangelogUrl(Release release) =>
		$"https://raw.githubusercontent.com/SharpMUSH/SharpMUSH/{Uri.EscapeDataString(release.Tag)}/CHANGELOG.md";

	/// <summary>
	/// The Docker Hub page that answers 200 once the release's all-in-one image is pushed. The release workflow
	/// builds the images after the release is published, the all-in-one last, so an announcement waits for it.
	/// </summary>
	public static string ImageUrl(Release release) =>
		$"https://hub.docker.com/v2/namespaces/sharpmush/repositories/sharpmush-allinone/tags/{Uri.EscapeDataString(release.Version)}";

	/// <summary>Reads the releases API's answer.</summary>
	public static IReadOnlyList<Release> Parse(string json)
	{
		using var document = JsonDocument.Parse(json);
		return [.. document.RootElement.EnumerateArray().Select(release => new Release(
			release.GetProperty("tag_name").GetString() ?? "",
			release.GetProperty("html_url").GetString() ?? "",
			release.GetProperty("prerelease").GetBoolean(),
			release.GetProperty("draft").GetBoolean(),
			release.TryGetProperty("published_at", out var at) && at.ValueKind == JsonValueKind.String
				? DateTimeOffset.Parse(at.GetString()!, CultureInfo.InvariantCulture)
				: null))];
	}

	/// <summary>
	/// The engine releases published after <paramref name="since"/>, oldest first: <c>vX.Y.Z</c> tags only, so the
	/// plugin NuGet and template releases, drafts and prereleases are left out.
	/// </summary>
	public static IReadOnlyList<Release> ToAnnounce(IEnumerable<Release> releases, DateTimeOffset since) =>
	[
		.. releases
			.Where(release => !release.Draft && !release.Prerelease && release.PublishedAt > since && EngineTag().IsMatch(release.Tag))
			.OrderBy(release => release.PublishedAt),
	];

	/// <summary>
	/// The text of the <c>## [version]</c> section of a changelog, without its heading or the comparison links at
	/// its end. Null when the changelog has no such section.
	/// </summary>
	public static string? Section(string changelog, string version)
	{
		changelog = changelog.Replace("\r\n", "\n");
		var heading = Regex.Match(changelog, $@"^## \[{Regex.Escape(version)}\][^\n]*$", RegexOptions.Multiline);
		if (!heading.Success)
		{
			return null;
		}

		var rest = changelog[(heading.Index + heading.Length)..];
		var next = NextVersion().Match(rest);
		var body = next.Success ? rest[..next.Index] : rest;
		var lines = body.Split('\n').Where(line => !ReferenceLink().IsMatch(line));
		var text = string.Join('\n', lines).Trim();
		return text.Length == 0 ? null : text;
	}

	/// <summary>The most characters one announcement message holds: Discord's limit, less a buffer of 100.</summary>
	public const int MessageLimit = ReplyText.DiscordLimit - 100;

	/// <summary>The top of the announcement: the version, how many entries each heading has, and the release's address.</summary>
	public static string Heading(Release release, string section)
	{
		var counts = Counts(section);
		var text = new StringBuilder($"## SharpMUSH {release.Version} is out\n");
		if (counts.Count > 0)
		{
			text.Append(string.Join(", ", counts.Select(count => $"{count.Count} {count.Heading.ToLowerInvariant()}"))).Append('\n');
		}

		return text.Append($"Release notes: {release.Url}").ToString();
	}

	/// <summary>
	/// The announcement, split at line breaks into messages of up to <see cref="MessageLimit"/> characters, to post one
	/// after another in the channel: the heading, then the whole section with its headings and formatting as the
	/// changelog has them. With a <paramref name="roleId"/>, the first message opens with a line that pings that role.
	/// </summary>
	public static IReadOnlyList<string> Messages(Release release, string section, ulong roleId = 0)
	{
		var heading = Heading(release, section);
		if (roleId != 0)
		{
			heading = $"{RoleMention(roleId)}\n{heading}";
		}

		return ReplyText.Split(section.Length == 0 ? heading : $"{heading}\n\n{section}", MessageLimit);
	}

	/// <summary>How Discord writes a mention of a role in a message.</summary>
	public static string RoleMention(ulong roleId) => $"<@&{roleId}>";

	/// <summary>
	/// Each <c>### heading</c> of a section with the number of entries under it, in the order they first come. A
	/// heading that comes twice, as Changed does in 1.1.2, is counted once with both lists.
	/// </summary>
	public static IReadOnlyList<(string Heading, int Count)> Counts(string section)
	{
		var counts = new List<(string Heading, int Count)>();
		var current = -1;
		foreach (var line in section.Replace("\r\n", "\n").Split('\n'))
		{
			if (line.StartsWith("### ", StringComparison.Ordinal))
			{
				var heading = line[4..].Trim();
				current = counts.FindIndex(count => count.Heading.Equals(heading, StringComparison.OrdinalIgnoreCase));
				if (current < 0)
				{
					counts.Add((heading, 0));
					current = counts.Count - 1;
				}
			}
			else if (line.StartsWith("- ", StringComparison.Ordinal) && current >= 0)
			{
				counts[current] = (counts[current].Heading, counts[current].Count + 1);
			}
		}

		return [.. counts.Where(count => count.Count > 0)];
	}

	[GeneratedRegex(@"^v\d+\.\d+\.\d+$")]
	private static partial Regex EngineTag();

	[GeneratedRegex(@"^## ", RegexOptions.Multiline)]
	private static partial Regex NextVersion();

	[GeneratedRegex(@"^\[[^\]]+\]:\s*\S+\s*$")]
	private static partial Regex ReferenceLink();
}
