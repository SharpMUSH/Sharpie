using Sharpie.Core.Answering;

namespace Sharpie.Tests;

public class WritingCheckTests
{
	[Test]
	public async Task FindsTheWordingFromTheLiveAnswer()
	{
		var found = WritingCheck.Find("Yes, they're different, and every page I've read agrees on how.\n\nThe rule:\n- Use %:\n\nWell, actually, SharpMUSH differs.");

		await Assert.That(found).Contains("\"every page\"");
		await Assert.That(found).Contains("\"well, actually\"");
		await Assert.That(found).Contains("a label before a sentence, like \"The rule:\"");
	}

	[Test]
	public async Task SkipsCode()
	{
		var found = WritingCheck.Find("Set it like this:\n```\n&DATA`LANDSCAPE me=robust — delve\n```\nThen read `get(me/data)`, a robust read.");

		await Assert.That(found).IsEquivalentTo(["\"robust\""]);
	}

	[Test]
	[Arguments("Store the objid, ensuring the check holds later.", "a trailing clause like \", ensuring ...\"")]
	[Arguments("It's worth noting that %# is a dbref.", "\"it's worth noting\"")]
	[Arguments("It’s worth noting that %# is a dbref.", "\"it's worth noting\"")]
	[Arguments("This is crucial.", "\"crucial\"")]
	[Arguments("A dbref — the number.", "an em dash")]
	[Arguments("Certainly! Here it is.", "\"Certainly!\" or \"Absolutely!\"")]
	[Arguments("This is vital.", "\"vital\"")]
	[Arguments("Your softcode journey starts here.", "\"journey\"")]
	[Arguments("This will unlock more power.", "\"unlock\"")]
	public async Task NamesWhatItFound(string reply, string name) =>
		await Assert.That(WritingCheck.Find(reply)).Contains(name);

	[Test]
	[Arguments("~~~~\nrobust\n~~~~\nThis is crucial.")]
	[Arguments("Use ``robust`` here. This is crucial.")]
	[Arguments("````\nrobust\n```\nstill robust\n````\nThis is crucial.")]
	public async Task SkipsEveryKindOfCode(string reply) =>
		await Assert.That(WritingCheck.Find(reply)).IsEquivalentTo(["\"crucial\""]);

	[Test]
	[Arguments("%# is the enactor's dbref, like #10.")]
	[Arguments("Use iter() over the list and @assert each input.")]
	[Arguments("The keyword list is short.")]
	[Arguments("Type @unlock door to clear the lock.")]
	[Arguments("```\nrobust\n")]
	public async Task PlainAnswersPass(string reply) =>
		await Assert.That(WritingCheck.Find(reply)).IsEmpty();

	[Test]
	[Arguments("Store it in &DATA`42`TO me=%: and check it later.")]
	[Arguments("Name the tree CMD`SETRANK.")]
	[Arguments("Use `CMD`SETRANK` for the command.")]
	public async Task FindsSoftcodeLeftOutsideCode(string reply) =>
		await Assert.That(WritingCheck.Find(reply)).Contains(WritingCheck.BacktickOutsideCode);

	[Test]
	[Arguments("Name the tree ``CMD`SETRANK``.")]
	[Arguments("A tree that ends in a backtick: `` CMD` ``.")]
	[Arguments("Set it:\n```\n&DATA`42`TO me=%:\n```")]
	[Arguments("Type a literal \\` to get a backtick.")]
	[Arguments("Sources: https://sharpmush.com/ (`help substitutions`)")]
	public async Task CodedSoftcodePasses(string reply) =>
		await Assert.That(WritingCheck.Find(reply)).DoesNotContain(WritingCheck.BacktickOutsideCode);

	[Test]
	public async Task TheRewriteRequestNamesTheWordingAndKeepsTheSources()
	{
		var request = WritingCheck.RewriteRequest(["\"crucial\"", "an em dash"]);

		await Assert.That(request).Contains("\"crucial\", an em dash");
		await Assert.That(request).Contains("Sources line");
	}
}
