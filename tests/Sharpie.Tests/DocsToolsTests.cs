using System.Text.Json;
using Sharpie.Core.Answering;
using Sharpie.Core.Corpus;
using Sharpie.Core.Search;

namespace Sharpie.Tests;

public class DocsToolsTests
{
	private static DocsTools Tools()
	{
		var path = Path.Combine(Path.GetTempPath(), $"sharpie-tools-{Guid.NewGuid():N}.db");
		DocsIndex.Build(path,
		[
			new DocPage("https://sharpmush.com/reference/sharpmush-help/substitutions/", "Substitutions", "docs", "substitutions",
				[new DocSection("", "", "%# = dbref of the ENACTOR", "substitutions")]),
		]);
		return new DocsTools(new DocsIndex(path));
	}

	private static Dictionary<string, JsonElement> Input(string key, string value) =>
		new() { [key] = JsonSerializer.SerializeToElement(value) };

	[Test]
	public async Task SearchListsAddressesAndHelpTopics()
	{
		var outcome = Tools().Run(DocsTools.Search, Input("query", "enactor"));

		await Assert.That(outcome.Text).Contains("https://sharpmush.com/reference/sharpmush-help/substitutions/");
		await Assert.That(outcome.Text).Contains("In game: help substitutions");
	}

	[Test]
	public async Task ReadRecordsThePage()
	{
		var outcome = Tools().Run(DocsTools.Read, Input("url", "https://sharpmush.com/reference/sharpmush-help/substitutions/#x"));

		await Assert.That(outcome.IsError).IsFalse();
		await Assert.That(outcome.PageRead).IsEqualTo("https://sharpmush.com/reference/sharpmush-help/substitutions/");
	}

	[Test]
	public async Task ReadingAnUnknownAddressIsAnError() =>
		await Assert.That(Tools().Run(DocsTools.Read, Input("url", "https://example.com/")).IsError).IsTrue();

	[Test]
	public async Task HandOverCarriesTheReason() =>
		await Assert.That(Tools().Run(DocsTools.HandOver, Input("reason", "Not in the docs.")).HandOverReason).IsEqualTo("Not in the docs.");

	[Test]
	public async Task UnknownToolIsAnError() =>
		await Assert.That(Tools().Run("rm_rf", Input("x", "y")).IsError).IsTrue();

	[Test]
	public async Task EditCarriesTheCorrectedAnswer()
	{
		var outcome = Tools().Run(DocsTools.EditAnswer, Input("text", "Use `%:` to store it.\n\nSources: https://sharpmush.com/"));

		await Assert.That(outcome.IsError).IsFalse();
		await Assert.That(outcome.EditedAnswer).IsEqualTo("Use `%:` to store it.\n\nSources: https://sharpmush.com/");
	}

	[Test]
	[Arguments("")]
	[Arguments("This is crucial.")]
	[Arguments("Store it in &DATA`42`TO me=%:.")]
	public async Task EditRefusesAnAnswerThatCannotBePosted(string text)
	{
		var outcome = Tools().Run(DocsTools.EditAnswer, Input("text", text));

		await Assert.That(outcome.IsError).IsTrue();
		await Assert.That(outcome.EditedAnswer).IsNull();
	}

	[Test]
	public async Task EditRefusesAnAnswerTooLongForOneMessage()
	{
		var outcome = Tools().Run(DocsTools.EditAnswer, Input("text", new string('a', DocsTools.MaxEditCharacters + 1)));

		await Assert.That(outcome.IsError).IsTrue();
	}
}
