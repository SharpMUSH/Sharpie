using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sharpie.Core.Corpus;

/// <summary>Reads one Markdown or MDX file into a <see cref="DocPage"/>.</summary>
public static partial class MarkdownPage
{
	private static readonly HashSet<string> HtmlTags = new(StringComparer.OrdinalIgnoreCase)
	{
		"a", "b", "i", "u", "em", "strong", "code", "pre", "p", "div", "span", "br", "hr", "img", "sup", "sub",
		"details", "summary", "table", "thead", "tbody", "tr", "td", "th", "ul", "ol", "li", "kbd", "small",
	};

	/// <param name="helpTopics">
	/// True for a page of the in-game help. Its sections are help topics too: the name the page's metadata
	/// gives a section, else the page's own name, else the heading itself, as on the pages that collect
	/// several short topics under no name of their own.
	/// </param>
	/// <param name="nestSubheadings">
	/// True to name a third-level section after the second-level one it sits under too, as
	/// "[1.0.3] - 2026-11-18 › Added" in a changelog, where the third-level headings repeat under every
	/// version and mean nothing alone.
	/// </param>
	public static DocPage Parse(string url, string source, string fallbackTitle, string markdown, bool helpTopics = false,
		bool nestSubheadings = false)
	{
		var text = markdown.Replace("\r\n", "\n");
		var (frontMatter, body) = SplitFrontMatter(text);
		var title = FrontMatterValue(frontMatter, "title") ?? FirstHeading(body) ?? fallbackTitle;
		var (helpTopic, sectionTopics) = HelpLookup(body);
		var sections = Split(Clean(body), nestSubheadings);
		if (helpTopics)
		{
			sections = sections
				.Select(s => s with
				{
					HelpTopic = s.Heading.Length == 0
						? helpTopic
						: sectionTopics.GetValueOrDefault(s.Heading) ?? helpTopic ?? s.Heading,
				})
				.ToList();
		}

		return new DocPage(url, title, source, helpTopic, sections);
	}

	private static (string FrontMatter, string Body) SplitFrontMatter(string text)
	{
		if (!text.StartsWith("---\n", StringComparison.Ordinal))
		{
			return ("", text);
		}

		var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
		if (end < 0)
		{
			return ("", text);
		}

		var after = text.IndexOf('\n', end + 4);
		return (text[4..end], after < 0 ? "" : text[(after + 1)..]);
	}

	private static string? FrontMatterValue(string frontMatter, string key)
	{
		foreach (var line in frontMatter.Split('\n'))
		{
			if (!line.StartsWith(key + ":", StringComparison.Ordinal))
			{
				continue;
			}

			var value = line[(key.Length + 1)..].Trim();
			if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
			{
				value = value[1..^1].Replace("\\\"", "\"");
			}

			return value.Length == 0 ? null : value;
		}

		return null;
	}

	private static string? FirstHeading(string body)
	{
		foreach (var line in body.Split('\n'))
		{
			if (line.StartsWith("# ", StringComparison.Ordinal))
			{
				return line[2..].Trim();
			}
		}

		return null;
	}

	private static (string? Lookup, Dictionary<string, string> Sections) HelpLookup(string body)
	{
		var sections = new Dictionary<string, string>(StringComparer.Ordinal);
		var match = HelpArticleComment().Match(body);
		if (!match.Success)
		{
			return (null, sections);
		}

		try
		{
			using var json = JsonDocument.Parse(match.Groups["json"].Value);
			var root = json.RootElement;
			if (root.TryGetProperty("sections", out var list) && list.ValueKind == JsonValueKind.Array)
			{
				foreach (var section in list.EnumerateArray())
				{
					if (section.TryGetProperty("heading", out var heading) && heading.ValueKind == JsonValueKind.String
						&& section.TryGetProperty("lookup", out var name) && name.ValueKind == JsonValueKind.String)
					{
						sections[heading.GetString()!] = name.GetString()!;
					}
				}
			}

			var lookup = root.TryGetProperty("lookup", out var value) && value.ValueKind == JsonValueKind.String
				? value.GetString()
				: null;
			return (lookup, sections);
		}
		catch (JsonException)
		{
			return (null, sections);
		}
	}

	private static string Clean(string body)
	{
		var lines = body.Split('\n');
		var imported = ImportedComponents(lines);
		var output = new StringBuilder(body.Length);
		var prose = new StringBuilder();
		Fence? fence = null;
		var inComment = false;

		void FlushProse()
		{
			foreach (var raw in HtmlComment().Replace(prose.ToString(), "").Split('\n'))
			{
				if (MdxStatement().IsMatch(raw))
				{
					continue;
				}

				var line = Tag().Replace(raw, match => IsMarkupTag(match.Groups["name"].Value, imported)
					? match.Groups["name"].Value.Equals("br", StringComparison.OrdinalIgnoreCase) ? "\n" : ""
					: match.Value);
				output.Append(line.TrimEnd()).Append('\n');
			}

			prose.Clear();
		}

		foreach (var line in lines)
		{
			if (fence is { } open)
			{
				output.Append(line).Append('\n');
				if (open.ClosedBy(line))
				{
					fence = null;
				}

				continue;
			}

			// A comment that has not closed yet hides everything up to its end, fence-like lines included.
			if (inComment)
			{
				prose.Append(line).Append('\n');
				inComment = LeavesCommentOpen(line, open: true);
				continue;
			}

			if (LeavesCommentOpen(line, open: false))
			{
				prose.Append(line).Append('\n');
				inComment = true;
				continue;
			}

			if (Fence.OpenedBy(line) is { } opened)
			{
				FlushProse();
				fence = opened;
				output.Append(line).Append('\n');
				continue;
			}

			prose.Append(line).Append('\n');
		}

		FlushProse();
		return BlankRuns().Replace(output.ToString(), "\n\n").Trim();
	}

	/// <summary>
	/// Whether an HTML comment is open at the end of a line, given whether one was open at its start. Each
	/// <c>--&gt;</c> closes the open comment and each <c>&lt;!--</c> outside one opens another, in order.
	/// </summary>
	private static bool LeavesCommentOpen(string line, bool open)
	{
		var at = 0;
		while (true)
		{
			var next = line.IndexOf(open ? "-->" : "<!--", at, StringComparison.Ordinal);
			if (next < 0)
			{
				return open;
			}

			at = next + (open ? 3 : 4);
			open = !open;
		}
	}

	/// <summary>The components a page imports, from its <c>import</c> lines outside code blocks.</summary>
	private static HashSet<string> ImportedComponents(string[] lines)
	{
		var names = new HashSet<string>(StringComparer.Ordinal);
		Fence? fence = null;
		foreach (var line in lines)
		{
			if (fence is { } open)
			{
				fence = open.ClosedBy(line) ? null : open;
				continue;
			}

			fence = Fence.OpenedBy(line);
			if (fence is not null)
			{
				continue;
			}

			var import = ImportStatement().Match(line);
			if (!import.Success)
			{
				continue;
			}

			foreach (var name in ImportName().Matches(import.Groups["names"].Value).Select(m => m.Value))
			{
				names.Add(name);
			}
		}

		return names;
	}

	/// <summary>
	/// HTML tags and the MDX components a page imports are markup. Anything else in angle brackets, such as
	/// <c>&lt;OOC&gt;</c> or <c>&lt;Exit&gt;</c> in a help example, is text the reader should see.
	/// </summary>
	private static bool IsMarkupTag(string name, HashSet<string> imported) =>
		HtmlTags.Contains(name) || imported.Contains(name.Split('.')[0]);

	/// <summary>A fenced code block: its mark (backtick or tilde) and how many of them opened it.</summary>
	private readonly record struct Fence(char Mark, int Length)
	{
		public static Fence? OpenedBy(string line)
		{
			var trimmed = line.TrimStart();
			if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
			{
				return null;
			}

			var run = Run(trimmed, trimmed[0]);
			return run >= 3 ? new Fence(trimmed[0], run) : null;
		}

		public bool ClosedBy(string line)
		{
			var trimmed = line.Trim();
			return trimmed.Length >= Length && Run(trimmed, Mark) == trimmed.Length;
		}

		private static int Run(string text, char mark)
		{
			var run = 0;
			while (run < text.Length && text[run] == mark)
			{
				run++;
			}

			return run;
		}
	}

	private static List<DocSection> Split(string clean, bool nestSubheadings)
	{
		var sections = new List<DocSection>();
		var heading = "";
		var anchor = "";
		var parent = "";
		var anchors = new HashSet<string>(StringComparer.Ordinal);
		var current = new StringBuilder();
		Fence? fence = null;

		void Flush()
		{
			var text = current.ToString().Trim();
			if (text.Length > 0 || heading.Length > 0)
			{
				sections.Add(new DocSection(heading, anchor, text));
			}

			current.Clear();
		}

		foreach (var line in clean.Split('\n'))
		{
			if (fence is { } open)
			{
				fence = open.ClosedBy(line) ? null : open;
				current.Append(line).Append('\n');
				continue;
			}

			fence = Fence.OpenedBy(line);
			if (fence is null && (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("### ", StringComparison.Ordinal)))
			{
				Flush();
				var own = line.TrimStart('#').Trim();
				var subheading = line.StartsWith("### ", StringComparison.Ordinal);
				parent = subheading ? parent : own;
				heading = nestSubheadings && subheading && parent.Length > 0 ? $"{parent} › {own}" : own;
				anchor = UniqueAnchor(Slug(own), anchors);
				continue;
			}

			// A heading that starts no section, such as the title or a fourth-level one, still takes its anchor,
			// so a later heading with the same text is numbered as the rendered page numbers it.
			if (fence is null && OtherHeading().Match(line) is { Success: true } other)
			{
				UniqueAnchor(Slug(other.Groups["text"].Value.Trim()), anchors);
			}

			if (fence is null && line.StartsWith("# ", StringComparison.Ordinal) && sections.Count == 0 && current.Length == 0)
			{
				continue;
			}

			current.Append(line).Append('\n');
		}

		Flush();
		return sections;
	}

	/// <summary>
	/// A heading's fragment as GitHub and Starlight give it when the same one comes again on a page: the
	/// second <c>added</c> is <c>added-1</c>, the third <c>added-2</c>.
	/// </summary>
	private static string UniqueAnchor(string slug, HashSet<string> taken)
	{
		var anchor = slug;
		for (var n = 1; !taken.Add(anchor); n++)
		{
			anchor = $"{slug}-{n}";
		}

		return anchor;
	}

	/// <summary>The fragment Starlight gives a heading: lower case, punctuation dropped, spaces as hyphens.</summary>
	public static string Slug(string heading)
	{
		var slug = new StringBuilder(heading.Length);
		foreach (var c in heading.ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
			{
				slug.Append(c);
			}
			else if (char.IsWhiteSpace(c))
			{
				slug.Append('-');
			}
		}

		return slug.ToString();
	}

	[GeneratedRegex(@"<!--\s*help-article\s*(?<json>\{.*?\})\s*-->", RegexOptions.Singleline)]
	private static partial Regex HelpArticleComment();

	[GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
	private static partial Regex HtmlComment();

	[GeneratedRegex(@"^\s*(import|export)\s.+$")]
	private static partial Regex MdxStatement();

	[GeneratedRegex(@"^\s*import\s+(?<names>.+?)\s+from\s")]
	private static partial Regex ImportStatement();

	[GeneratedRegex(@"(?<![\w$])[A-Z][A-Za-z0-9_]*(?![\w$])")]
	private static partial Regex ImportName();

	[GeneratedRegex(@"</?(?<name>[A-Za-z][A-Za-z0-9.]*)(\s[^<>]*)?/?>")]
	private static partial Regex Tag();

	[GeneratedRegex(@"^(?:#|#{4,6})(?:[ \t]+(?<text>.*?))?[ \t]*#*[ \t]*$")]
	private static partial Regex OtherHeading();

	[GeneratedRegex(@"\n{3,}")]
	private static partial Regex BlankRuns();
}
