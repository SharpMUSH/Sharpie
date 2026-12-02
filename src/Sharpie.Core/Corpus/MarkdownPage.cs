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
	public static DocPage Parse(string url, string source, string fallbackTitle, string markdown, bool helpTopics = false)
	{
		var text = markdown.Replace("\r\n", "\n");
		var (frontMatter, body) = SplitFrontMatter(text);
		var title = FrontMatterValue(frontMatter, "title") ?? FirstHeading(body) ?? fallbackTitle;
		var (helpTopic, sectionTopics) = HelpLookup(body);
		var sections = Split(Clean(body));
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
		body = HtmlComment().Replace(body, "");
		var output = new StringBuilder(body.Length);
		var inFence = false;
		foreach (var raw in body.Split('\n'))
		{
			var line = raw;
			if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
			{
				inFence = !inFence;
				output.Append(line).Append('\n');
				continue;
			}

			if (inFence)
			{
				output.Append(line).Append('\n');
				continue;
			}

			if (MdxStatement().IsMatch(line))
			{
				continue;
			}

			line = Tag().Replace(line, match => IsMarkupTag(match.Groups["name"].Value)
				? match.Groups["name"].Value.Equals("br", StringComparison.OrdinalIgnoreCase) ? "\n" : ""
				: match.Value);
			output.Append(line.TrimEnd()).Append('\n');
		}

		return BlankRuns().Replace(output.ToString(), "\n\n").Trim();
	}

	/// <summary>
	/// HTML tags and PascalCase MDX components are markup. Anything else in angle brackets, such as
	/// <c>&lt;OOC&gt;</c> or <c>&lt;Exit&gt;</c> in a help example, is text the reader should see.
	/// </summary>
	private static bool IsMarkupTag(string name) =>
		HtmlTags.Contains(name) || (name.Length > 1 && char.IsUpper(name[0]) && char.IsLower(name[1]));

	private static List<DocSection> Split(string clean)
	{
		var sections = new List<DocSection>();
		var heading = "";
		var current = new StringBuilder();
		var inFence = false;

		void Flush()
		{
			var text = current.ToString().Trim();
			if (text.Length > 0 || heading.Length > 0)
			{
				sections.Add(new DocSection(heading, Slug(heading), text));
			}

			current.Clear();
		}

		foreach (var line in clean.Split('\n'))
		{
			if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
			{
				inFence = !inFence;
			}

			if (!inFence && (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("### ", StringComparison.Ordinal)))
			{
				Flush();
				heading = line.TrimStart('#').Trim();
				continue;
			}

			if (!inFence && line.StartsWith("# ", StringComparison.Ordinal) && sections.Count == 0 && current.Length == 0)
			{
				continue;
			}

			current.Append(line).Append('\n');
		}

		Flush();
		return sections;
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

	[GeneratedRegex(@"</?(?<name>[A-Za-z][A-Za-z0-9.]*)(\s[^<>]*)?/?>")]
	private static partial Regex Tag();

	[GeneratedRegex(@"\n{3,}")]
	private static partial Regex BlankRuns();
}
