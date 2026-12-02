using System.Text.RegularExpressions;

namespace Sharpie.Core.Answering;

/// <summary>
/// Finds the phrases Sharpie must never write, from Wikipedia's "Signs of AI writing" and Sharpie's own list,
/// in the prose of a reply, and softcode left outside code where Discord would format it. Code blocks and
/// inline code are skipped, since softcode can contain any word.
/// </summary>
public static partial class WritingCheck
{
	/// <summary>
	/// The name shown for a backtick left in the prose: softcode written as plain text, or inline code closed
	/// too early by a backtick inside it. Discord turns it into broken formatting.
	/// </summary>
	public const string BacktickOutsideCode =
		"a backtick outside code (softcode goes in a ``` block, or in ``double backticks`` when it contains one)";

	/// <summary>Each pattern with the name the rewrite request shows for it.</summary>
	private static readonly (string Name, Regex Pattern)[] Patterns =
	[
		.. Words(
			"additionally", "align with", "aligns with", "boasts", "bolster", "bolstered", "crucial", "deep dive",
			"delve", "delves", "elevate", "embark", "empower", "enduring", "enhance", "enhances", "foster",
			"fosters", "fostering", "furthermore", "game-changer", "garner", "harness", "interplay", "intricate",
			"intricacies", "landscape", "leverage", "meticulous", "meticulously", "moreover", "multifaceted",
			"nuanced", "pivotal", "quietly", "realm", "robust", "seamless", "seamlessly", "showcase", "showcases",
			"streamline", "tapestry", "testament", "underscore", "underscores", "utilize", "vibrant", "cutting-edge",
			"vital", "journey", "unlock", "whether you're", "experts say",
			"serves as", "stands as", "it's worth noting", "it is worth noting", "it's important to", "it is important to",
			"in summary", "in conclusion", "to summarize", "i hope this helps", "let me know", "feel free",
			"happy coding", "great question", "good question", "i'd be happy to", "sure thing", "not just", "not only",
			"every page", "the docs are clear", "the docs agree", "i checked", "from what i can see",
			"here's the thing", "the short answer", "the short version", "the key is", "the key thing", "simply put",
			"in short", "well, actually", "rest assured", "trust me", "functions as", "universally", "dependable",
			"you're absolutely right", "would you like", "based on available information", "specific details are limited"),
		("a trailing clause like \", ensuring ...\"", TrailingClause()),
		("a label before a sentence, like \"The rule:\"", SignpostLabel()),
		("\"Certainly!\" or \"Absolutely!\"", Interjection()),
		("an em dash", EmDash()),
	];

	/// <summary>The banned phrases in the reply's prose, each named once, in the order of the list.</summary>
	public static IReadOnlyList<string> Find(string reply)
	{
		var outsideBlocks = CodeBlock().Replace(reply, " ");
		var prose = InlineCode().Replace(outsideBlocks, " ");
		var found = Patterns.Where(p => p.Pattern.IsMatch(prose)).Select(p => p.Name).ToList();
		// An attribute tree written as plain text, like DATA`42`TO, reads as a word with an inline code span
		// in its middle, so it is looked for before single-backtick spans are taken out.
		if (StrayBacktick().IsMatch(prose) || SplitTree().IsMatch(LongInlineCode().Replace(outsideBlocks, " ")))
		{
			found.Add(BacktickOutsideCode);
		}

		return found;
	}

	/// <summary>The request that asks Sharpie to rewrite a reply without the phrases found.</summary>
	public static string RewriteRequest(IReadOnlyList<string> found) =>
		"Your reply uses wording Sharpie never uses: " + string.Join(", ", found) + ". Rewrite it without them. " +
		"Keep every fact, every code block and the Sources line exactly as they are, and use no tools. " +
		"Send only the rewritten reply.";

	private static IEnumerable<(string, Regex)> Words(params string[] phrases) =>
		phrases.Select(p => ($"\"{p}\"", new Regex(
			@"(?<![\w'@&/])" + Regex.Escape(p).Replace("'", "['’]") + @"(?![\w'])",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));

	/// <summary>A fenced block, closed by a fence of the same character at least as long, or running to the end.</summary>
	[GeneratedRegex(@"(?ms)^[ \t]*(?<f>(?<c>[`~])\k<c>{2,}).*?(?:^[ \t]*\k<f>\k<c>*[ \t]*$|\z)")]
	private static partial Regex CodeBlock();

	/// <summary>An inline code span, opened and closed by the same run of backticks.</summary>
	[GeneratedRegex(@"(?<!`)(?<t>`+)(?!`)[^\n]*?(?<!`)\k<t>(?!`)")]
	private static partial Regex InlineCode();

	[GeneratedRegex(@"(?m)^\s*(the rule|one trap|the catch|the trick|the fix|the gotcha|bottom line|tl;?dr|key takeaway)\s*:", RegexOptions.IgnoreCase)]
	private static partial Regex SignpostLabel();

	[GeneratedRegex(@"(?m)^\s*(certainly|absolutely|of course)\s*[!,.]", RegexOptions.IgnoreCase)]
	private static partial Regex Interjection();

	[GeneratedRegex(@",\s+(ensuring|highlighting|underscoring|showcasing|emphasizing|reflecting|making it)\b", RegexOptions.IgnoreCase)]
	private static partial Regex TrailingClause();

	/// <summary>An inline code span opened and closed by two or more backticks, which may hold single ones.</summary>
	[GeneratedRegex(@"(?<!`)(?<t>``+)(?!`)[^\n]*?(?<!`)\k<t>(?!`)")]
	private static partial Regex LongInlineCode();

	/// <summary>A single-backtick span with a letter or digit against both of its ends: <c>DATA`42`TO</c>.</summary>
	[GeneratedRegex(@"\w`[^`\s]+`\w")]
	private static partial Regex SplitTree();

	/// <summary>A backtick that no code span or block took, and that no backslash escapes.</summary>
	[GeneratedRegex(@"(?<!\\)`")]
	private static partial Regex StrayBacktick();

	[GeneratedRegex(@"—")]
	private static partial Regex EmDash();
}
