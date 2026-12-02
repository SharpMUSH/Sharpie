namespace Sharpie.Core.Corpus;

/// <summary>One page of the public docs, split at its second- and third-level headings.</summary>
/// <param name="Url">Where a reader finds the page; the address Sharpie cites.</param>
/// <param name="Title">The page title.</param>
/// <param name="Source">The corpus it came from, such as <c>docs</c> or <c>guide</c>.</param>
/// <param name="HelpTopic">The in-game <c>help</c> name of the page, when it is a help topic.</param>
/// <param name="Sections">The page's text, in reading order.</param>
public sealed record DocPage(string Url, string Title, string Source, string? HelpTopic, IReadOnlyList<DocSection> Sections);

/// <param name="Heading">The section heading; empty for the text above the first heading.</param>
/// <param name="Anchor">The heading's fragment on the page, empty for the first section.</param>
/// <param name="Text">The section's text with markup the reader never sees removed.</param>
/// <param name="HelpTopic">The in-game <c>help</c> name of this section, when it is one.</param>
public sealed record DocSection(string Heading, string Anchor, string Text, string? HelpTopic = null);
