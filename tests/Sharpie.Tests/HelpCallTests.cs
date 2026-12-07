using Sharpie.Core.Answering;
using Sharpie.Core.Corpus;
using Sharpie.Core.Search;

namespace Sharpie.Tests;

public class HelpCallTests
{
	[Test]
	[Arguments("@help iter()", "iter()")]
	[Arguments("  @HELP   @dolist  ", "@dolist")]
	[Arguments("@help `iter()`", "iter()")]
	[Arguments("@help", "help")]
	[Arguments("@help\nsubstitutions", "substitutions")]
	public async Task ReadsTheTopicOfAnAtHelpCall(string message, string topic) =>
		await Assert.That(HelpCall.Topic(message)).IsEqualTo(topic);

	[Test]
	[Arguments("help iter()")]
	[Arguments("@helpers can you look?")]
	[Arguments("what does @help iter() do?")]
	[Arguments("")]
	public async Task OtherMessagesAreNotAtHelpCalls(string message) =>
		await Assert.That(HelpCall.Topic(message)).IsNull();

	[Test]
	public async Task ALongTopicIsCut() =>
		await Assert.That(HelpCall.Topic("@help " + new string('x', 500))!.Length).IsEqualTo(HelpCall.MaxTopicCharacters);

	[Test]
	public async Task TheConversationKeepsTheNewestMessagesThatFit()
	{
		var conversation = HelpCall.Conversation(
		[
			new HelpCall.Line("Ada", new string('a', 60)),
			new HelpCall.Line("Bo", "my iter() prints nothing"),
			new HelpCall.Line("Cy", "   "),
			new HelpCall.Line("Di", "did you use %i0?"),
		], maxCharacters: 60);

		await Assert.That(conversation).IsEqualTo("Bo: my iter() prints nothing\nDi: did you use %i0?");
	}

	[Test]
	public async Task TheRequestCarriesTheEntryTheConversationAndTheFacts()
	{
		var request = HelpCall.Request("iter()", "# iter()\nIn game: help iter()", "general", "Bo: my iter() prints nothing", ["Runs SharpMUSH 1.2"]);

		await Assert.That(request).Contains("""<help_call topic="iter()" channel="general">""");
		await Assert.That(request).Contains("<help_entry>\n# iter()\nIn game: help iter()\n</help_entry>");
		await Assert.That(request).Contains("<channel>\nBo: my iter() prints nothing\n</channel>");
		await Assert.That(request).Contains("- Runs SharpMUSH 1.2");
	}

	[Test]
	public async Task WithoutAnEntryOrTalkTheRequestSaysSo()
	{
		var request = HelpCall.Request("frobnicate", null, "general", "", []);

		await Assert.That(request).Contains("No help topic is named \"frobnicate\"");
		await Assert.That(request).Contains("<channel>\n[No recent messages.]\n</channel>");
		await Assert.That(request).DoesNotContain("<member_facts>");
	}

	[Test]
	public async Task QuotesInTheTopicAndChannelCannotCloseTheAttribute() =>
		await Assert.That(HelpCall.Request("a\"b", null, "c\"d", "", [])).Contains("""<help_call topic="a'b" channel="c'd">""");

	[Test]
	public async Task SharpieIsToldHowToAnswerAnAtHelpCall()
	{
		await Assert.That(SharpiePrompt.System).Contains("# @help in other channels");
		await Assert.That(SharpiePrompt.System).Contains("<help_call");
	}

	[Test]
	public async Task FindsAHelpEntryByItsTopicIgnoringCaseAndParentheses()
	{
		var path = Path.Combine(Path.GetTempPath(), $"sharpie-help-{Guid.NewGuid():N}.db");
		DocsIndex.Build(path,
		[
			new DocPage("https://sharpmush.com/reference/sharpmush-help/iter-function/", "iter()", "docs", "iter()",
			[
				new DocSection("", "", "iter(<list>, <pattern>) evaluates the pattern for each element.", "iter()"),
			]),
			new DocPage("https://sharpmush.com/reference/sharpmush-help/substitutions/", "Substitutions", "docs", "substitutions",
			[
				new DocSection("", "", "%# = the enactor", "substitutions"),
				new DocSection("Registers", "registers", "%q0 through %q9 read the q-registers", "%q"),
			]),
		]);
		var index = new DocsIndex(path);

		await Assert.That(index.HelpEntry("ITER")).Contains("evaluates the pattern");
		await Assert.That(index.HelpEntry("iter()")).Contains("In game: help iter()");
		await Assert.That(index.HelpEntry("%q")).Contains("q-registers");
		await Assert.That(index.HelpEntry("%q")).DoesNotContain("the enactor");
		await Assert.That(index.HelpEntry("nothing-here")).IsNull();
	}
}
