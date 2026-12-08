namespace Sharpie.Core.Corpus;

/// <summary>A public repository Sharpie reads, and how its files map to addresses a reader can open.</summary>
/// <param name="SparsePaths">
/// When set, the only files checked out, for a repository much larger than the pages Sharpie reads from it.
/// </param>
/// <param name="NestSubheadings">Whether a third-level section is named after its second-level one too.</param>
public sealed record CorpusSource(
	string Name,
	string Repository,
	string Branch,
	string Root,
	Func<string, bool> Includes,
	Func<string, string> UrlFor,
	Func<string, bool>? IsHelpTopic = null,
	IReadOnlyList<string>? SparsePaths = null,
	bool NestSubheadings = false)
{
	/// <summary>Every public source Sharpie answers from.</summary>
	public static IReadOnlyList<CorpusSource> Public { get; } =
	[
		new("docs", "https://github.com/SharpMUSH/SharpMUSH.Docs.git", "main", "src/content/docs",
			path => path.EndsWith(".md", StringComparison.Ordinal) || path.EndsWith(".mdx", StringComparison.Ordinal),
			DocsUrl,
			path => path.StartsWith("reference/sharpmush-help/", StringComparison.Ordinal)),
		new("guide", "https://github.com/SharpMUSH/SharpMUSH.Guide.git", "main", "",
			path => path.EndsWith(".md", StringComparison.Ordinal)
				&& (path.StartsWith("Guides/", StringComparison.Ordinal)
					|| path.StartsWith("Examples/", StringComparison.Ordinal)
					|| path == "skills/writing-sharpmush-softcode/SKILL.md"
					|| path == "Intro.md"),
			path => GitHubUrl("SharpMUSH.Guide", path)),
		new("packages", "https://github.com/SharpMUSH/SharpMUSH.Packages.git", "main", "",
			path => path.Count(c => c == '/') == 1 && path.EndsWith("/README.md", StringComparison.Ordinal),
			path => GitHubUrl("SharpMUSH.Packages", path)),
		new("changelog", "https://github.com/SharpMUSH/SharpMUSH.git", "main", "",
			path => path == "CHANGELOG.md",
			path => GitHubUrl("SharpMUSH", path),
			SparsePaths: ["/CHANGELOG.md"],
			NestSubheadings: true),
	];

	/// <summary>The sharpmush.com address of a file under the docs site's content folder.</summary>
	public static string DocsUrl(string path)
	{
		var slug = path;
		foreach (var ending in (string[])[".mdx", ".md"])
		{
			if (slug.EndsWith(ending, StringComparison.Ordinal))
			{
				slug = slug[..^ending.Length];
				break;
			}
		}

		if (slug == "index")
		{
			return "https://sharpmush.com/";
		}

		if (slug.EndsWith("/index", StringComparison.Ordinal))
		{
			slug = slug[..^"/index".Length];
		}

		return $"https://sharpmush.com/{slug.ToLowerInvariant()}/";
	}

	/// <summary>The GitHub address of a file on a SharpMUSH repository's main branch.</summary>
	public static string GitHubUrl(string repository, string path) =>
		$"https://github.com/SharpMUSH/{repository}/blob/main/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";
}
