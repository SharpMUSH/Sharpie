using Sharpie.Core.Corpus;

namespace Sharpie.Tests;

public class MarkdownPageTests
{
	private const string HelpPage = """
		---
		title: "$-commands"
		description: "SharpMUSH documentation for $-commands"
		---

		<!-- help-article
		{
		  "corpus": "help",
		  "id": "commands",
		  "lookup": "$-commands"
		}
		-->

		import { Aside } from '@astrojs/starlight/components';

		A $-command runs when someone types a matching line.<br>
		<Aside type="tip">Keep patterns short.</Aside>

		## Patterns and registers

		%0 holds the first wildcard. Output looks like <OOC> Bob says, "hi".

		```
		&CMD`HELLO me=$+hello *:@pemit %#=Hello, %0. <b>kept in code</b>
		```
		""";

	[Test]
	public async Task ReadsTitleAndHelpTopic()
	{
		var page = MarkdownPage.Parse("https://sharpmush.com/x/", "docs", "x", HelpPage);

		await Assert.That(page.Title).IsEqualTo("$-commands");
		await Assert.That(page.HelpTopic).IsEqualTo("$-commands");
	}

	[Test]
	public async Task SplitsAtHeadingsWithAnchors()
	{
		var page = MarkdownPage.Parse("https://sharpmush.com/x/", "docs", "x", HelpPage);

		await Assert.That(page.Sections.Count).IsEqualTo(2);
		await Assert.That(page.Sections[1].Heading).IsEqualTo("Patterns and registers");
		await Assert.That(page.Sections[1].Anchor).IsEqualTo("patterns-and-registers");
	}

	[Test]
	public async Task DropsMarkupButKeepsTextInAngleBrackets()
	{
		var page = MarkdownPage.Parse("https://sharpmush.com/x/", "docs", "x", HelpPage);
		var intro = page.Sections[0].Text;
		var patterns = page.Sections[1].Text;

		await Assert.That(intro).DoesNotContain("import");
		await Assert.That(intro).DoesNotContain("<Aside");
		await Assert.That(intro).Contains("Keep patterns short.");
		await Assert.That(intro).DoesNotContain("help-article");
		await Assert.That(patterns).Contains("<OOC>");
		await Assert.That(patterns).Contains("<b>kept in code</b>");
	}

	[Test]
	public async Task KeepsComponentsThePageDoesNotImport()
	{
		var page = MarkdownPage.Parse("u", "docs", "x", "import { Steps } from 'x';\n\n<Steps>Go <Exit> north.</Steps>\n");

		await Assert.That(page.Sections[0].Text).IsEqualTo("Go <Exit> north.");
	}

	[Test]
	public async Task CodeBlocksKeepCommentsAndLongerFences()
	{
		const string markdown = "Before.<!-- gone -->\n\n~~~~\n```\n## not a heading <!-- kept -->\n~~~~\n\n## Real\nAfter.\n";

		var page = MarkdownPage.Parse("u", "docs", "x", markdown);

		await Assert.That(page.Sections.Count).IsEqualTo(2);
		await Assert.That(page.Sections[0].Text).DoesNotContain("gone");
		await Assert.That(page.Sections[0].Text).Contains("## not a heading <!-- kept -->");
		await Assert.That(page.Sections[1].Heading).IsEqualTo("Real");
	}

	[Test]
	public async Task ACommentHidesTheFencesInsideIt()
	{
		var page = MarkdownPage.Parse("u", "docs", "x", "Before.\n<!--\n```\nhidden\n```\n-->\nAfter.\n");

		await Assert.That(page.Sections[0].Text).IsEqualTo("Before.\n\nAfter.");
	}

	[Test]
	public async Task ACommentOpenedAfterAnotherClosesOnTheSameLineHidesItsFences()
	{
		var page = MarkdownPage.Parse("u", "docs", "x", "Before.\n<!-- first\n--> <!-- second\n```\nhidden\n```\n-->\nAfter.\n");

		await Assert.That(page.Sections[0].Text).DoesNotContain("hidden");
		await Assert.That(page.Sections[0].Text).Contains("After.");
	}

	[Test]
	[Arguments("guides/roles.mdx", "https://sharpmush.com/guides/roles/")]
	[Arguments("index.mdx", "https://sharpmush.com/")]
	[Arguments("about/index.md", "https://sharpmush.com/about/")]
	public async Task MapsDocsPathsToSiteAddresses(string path, string url) =>
		await Assert.That(CorpusSource.DocsUrl(path)).IsEqualTo(url);

	[Test]
	public async Task EscapesGitHubPaths() =>
		await Assert.That(CorpusSource.GitHubUrl("SharpMUSH.Guide", "Guides/Getting Started.md"))
			.IsEqualTo("https://github.com/SharpMUSH/SharpMUSH.Guide/blob/main/Guides/Getting%20Started.md");
}

public class HelpTopicTests
{
	[Test]
	public async Task CollectionPageSectionsAreTheirOwnTopics()
	{
		var page = MarkdownPage.Parse("u", "docs", "x", "---\ntitle: Top\n---\n\n## Enactor\nWho set it off.\n\n## Executor\nWho runs it.\n", helpTopics: true);

		await Assert.That(page.Sections.Select(s => s.HelpTopic ?? "").ToList()).IsEquivalentTo(["Enactor", "Executor"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
	}

	[Test]
	public async Task NamedPageSectionsUseTheMetadataOrThePageName()
	{
		const string markdown = """
			---
			title: Layout
			---
			<!-- help-article
			{"lookup": "layout functions", "sections": [{"heading": "Tables", "lookup": "layout tables"}]}
			-->
			Intro.

			## Tables
			Rows.

			## A finger sheet
			Example.
			""";

		var page = MarkdownPage.Parse("u", "docs", "x", markdown, helpTopics: true);

		await Assert.That(page.Sections.Select(s => s.HelpTopic ?? "").ToList()).IsEquivalentTo(["layout functions", "layout tables", "layout functions"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
	}
}
