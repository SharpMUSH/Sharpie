using Sharpie.Core.Corpus;
using Sharpie.Core.Search;

namespace Sharpie.Tests;

public class DocsIndexTests
{
	private static DocsIndex BuildIndex()
	{
		var path = Path.Combine(Path.GetTempPath(), $"sharpie-index-{Guid.NewGuid():N}.db");
		DocsIndex.Build(path,
		[
			new DocPage("https://sharpmush.com/reference/sharpmush-help/substitutions/", "Substitutions", "docs", "substitutions",
			[
				new DocSection("", "", "%# = dbref of the ENACTOR (object that set off the command)"),
				new DocSection("Other substitutions", "other-substitutions", "%! = the dbref number of the object the command is on (the EXECUTOR)"),
			]),
			new DocPage("https://sharpmush.com/guides/roles/", "Staff Roles", "docs", null,
			[
				new DocSection("", "", "Give staff a role instead of the wizard bit."),
			]),
		]);
		return new DocsIndex(path);
	}

	[Test]
	public async Task MapListsEveryPageOncePerSourceInAFixedOrder()
	{
		var index = BuildIndex();

		var map = index.Map();

		await Assert.That(map).IsEqualTo("""
			## docs
			- Staff Roles | https://sharpmush.com/guides/roles/
			- Substitutions | https://sharpmush.com/reference/sharpmush-help/substitutions/ | help substitutions

			""".Replace("\r", ""));
		await Assert.That(index.Map()).IsEqualTo(map);
	}

	[Test]
	public async Task FindsSectionsByWords()
	{
		var index = BuildIndex();

		var hits = index.Search("who is the executor of a command?");

		await Assert.That(hits.Count).IsGreaterThanOrEqualTo(1);
		await Assert.That(hits[0].Url).IsEqualTo("https://sharpmush.com/reference/sharpmush-help/substitutions/#other-substitutions");
		await Assert.That(hits[0].HelpTopic).IsEqualTo("substitutions");
	}

	[Test]
	public async Task QuerySyntaxIsReadAsWords()
	{
		var index = BuildIndex();

		var hits = index.Search("roles\" OR NEAR( * -wizard:");

		await Assert.That(hits.Select(h => h.Title)).Contains("Staff Roles");
	}

	[Test]
	public async Task ReadsAWholePageWithItsHelpName()
	{
		var index = BuildIndex();

		var page = index.ReadPage("https://sharpmush.com/reference/sharpmush-help/substitutions#other-substitutions");

		await Assert.That(page).IsNotNull();
		await Assert.That(page!).Contains("In game: help substitutions");
		await Assert.That(page).Contains("EXECUTOR");
		await Assert.That(index.ReadPage("https://example.com/")).IsNull();
	}

	[Test]
	public async Task AFragmentStartsAtItsSection()
	{
		var index = BuildIndex();

		var page = index.ReadPage("https://sharpmush.com/reference/sharpmush-help/substitutions/#other-substitutions")!;
		var whole = index.ReadPage("https://sharpmush.com/reference/sharpmush-help/substitutions/")!;

		await Assert.That(page).Contains("EXECUTOR");
		await Assert.That(page).DoesNotContain("ENACTOR");
		await Assert.That(whole).Contains("ENACTOR");
	}

	[Test]
	public async Task SingleLetterFunctionNamesAreSearched() =>
		await Assert.That(DocsIndex.MatchExpression("u() or v()")).IsEqualTo("\"u\" OR \"or\" OR \"v\"");

	[Test]
	public async Task EmptyQueryFindsNothing() =>
		await Assert.That(BuildIndex().Search("?? !!")).IsEmpty();
}
