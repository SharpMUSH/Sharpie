using System.Text.Json;
using Sharpie.Core.Answering;
using Sharpie.Core.Corpus;
using Sharpie.Core.Memory;
using Sharpie.Core.Search;

namespace Sharpie.Tests;

public class MemoryTests
{
	private static readonly DateTimeOffset Start = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

	private static SharpieMemory Memory(FakeTime time) =>
		new(Path.Combine(Path.GetTempPath(), $"sharpie-memory-{Guid.NewGuid():N}.db"), time);

	private static Dictionary<string, JsonElement> Input(string key, string value) =>
		new() { [key] = JsonSerializer.SerializeToElement(value) };

	private static DocsTools Tools(SharpieMemory memory)
	{
		var path = Path.Combine(Path.GetTempPath(), $"sharpie-tools-{Guid.NewGuid():N}.db");
		DocsIndex.Build(path,
		[
			new DocPage("https://sharpmush.com/reference/sharpmush-help/substitutions/", "Substitutions", "docs", "substitutions",
				[new DocSection("", "", "%# = dbref of the ENACTOR", "substitutions")]),
		]);
		return new DocsTools(new DocsIndex(path), memory);
	}

	[Test]
	public async Task ANoteIsFoundBySearchAndReadByItsAddress()
	{
		var memory = Memory(new FakeTime(Start));
		var id = memory.AddNote(42, "How do I back up a Lightning world?", "Run @backup as a wizard; copies go to the backups folder.", "grave");
		var tools = Tools(memory);

		var search = tools.Run(DocsTools.Search, Input("query", "backup lightning world"));
		var read = tools.Run(DocsTools.Read, Input("url", $"note:{id}"));

		await Assert.That(search.Text).Contains($"Helper note {id}");
		await Assert.That(search.Text).Contains($"note:{id}");
		await Assert.That(read.IsError).IsFalse();
		await Assert.That(read.Text).Contains("Run @backup as a wizard");
		await Assert.That(read.PageRead).IsNull();
	}

	[Test]
	public async Task ARetiredNoteIsNoLongerUsed()
	{
		var memory = Memory(new FakeTime(Start));
		var id = memory.AddNote(42, "How do I back up a world?", "Run @backup.", "grave");

		await Assert.That(memory.RetireNote(id)).IsTrue();
		await Assert.That(memory.RetireNote(id)).IsFalse();
		await Assert.That(memory.SearchNotes("backup")).IsEmpty();
		await Assert.That(memory.Note(id)).IsNull();
		await Assert.That(Tools(memory).Run(DocsTools.Read, Input("url", $"note:{id}")).IsError).IsTrue();
	}

	[Test]
	public async Task TheListNamesEachNoteAndItsPost()
	{
		var memory = Memory(new FakeTime(Start));
		var id = memory.AddNote(42, "How do I back up a world?\nMore detail.", "Run @backup.", "grave");

		var list = SharpieMemory.List(memory.ActiveNotes(), "/sharpie-notes");

		await Assert.That(list).Contains($"**{id}** · 2026-12-03 · grave · <#42>\nHow do I back up a world?\n");
		await Assert.That(list).DoesNotContain("More detail.");
		await Assert.That(SharpieMemory.List([], "/sharpie-notes")).IsEqualTo("There are no Helper notes in use.");
	}

	[Test]
	public async Task FactsBelongToOneMemberAndExpire()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", time.GetUtcNow());
		memory.RememberFact(2, "Imported a PennMUSH database", time.GetUtcNow());

		await Assert.That(memory.FactsAbout(1)).IsEquivalentTo(["Runs SharpMUSH 1.1.3"]);
		await Assert.That(memory.FactsAbout(2)).IsEquivalentTo(["Imported a PennMUSH database"]);

		time.Advance(TimeSpan.FromDays(SharpieMemory.MemberFactDays + 1));
		await Assert.That(memory.FactsAbout(1)).IsEmpty();
	}

	[Test]
	public async Task RepeatingAFactKeepsItLonger()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", time.GetUtcNow());
		time.Advance(TimeSpan.FromDays(20));
		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", time.GetUtcNow());
		time.Advance(TimeSpan.FromDays(20));
		memory.Purge();

		await Assert.That(memory.FactsAbout(1)).IsEquivalentTo(["Runs SharpMUSH 1.1.3"]);
	}

	[Test]
	public async Task AMemberKeepsOnlyTheirNewestFacts()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		for (var i = 0; i < SharpieMemory.MaxFactsPerMember + 2; i++)
		{
			memory.RememberFact(1, $"Fact {i}", time.GetUtcNow());
			time.Advance(TimeSpan.FromMinutes(1));
		}

		var facts = memory.FactsAbout(1);
		await Assert.That(facts.Count).IsEqualTo(SharpieMemory.MaxFactsPerMember);
		await Assert.That(facts).DoesNotContain("Fact 0");
		await Assert.That(facts).Contains($"Fact {SharpieMemory.MaxFactsPerMember + 1}");
	}

	[Test]
	public async Task AMemberCanMakeSharpieForget()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", time.GetUtcNow());
		memory.RememberFact(1, "Uses the Scene package", time.GetUtcNow());

		await Assert.That(memory.ForgetMember(1)).IsEqualTo(2);
		await Assert.That(memory.FactsAbout(1)).IsEmpty();
	}

	[Test]
	public async Task AQuestionAskedBeforeForgetMeTeachesNothing()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		var askedAt = time.GetUtcNow();
		time.Advance(TimeSpan.FromSeconds(5));
		memory.ForgetMember(1);
		time.Advance(TimeSpan.FromSeconds(5));
		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", askedAt);

		await Assert.That(memory.FactsAbout(1)).IsEmpty();

		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", time.GetUtcNow());
		await Assert.That(memory.FactsAbout(1)).IsEquivalentTo(["Runs SharpMUSH 1.1.3"]);
	}

	[Test]
	public async Task ForgetMeOutlastsThePurge()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		var askedAt = time.GetUtcNow();
		time.Advance(TimeSpan.FromMinutes(1));
		memory.ForgetMember(1);
		time.Advance(TimeSpan.FromDays(SharpieMemory.MemberFactDays + 1));
		memory.Purge();
		memory.RememberFact(1, "Runs SharpMUSH 1.1.3", askedAt);

		await Assert.That(memory.FactsAbout(1)).IsEmpty();
	}

	[Test]
	public async Task FactsWithTheSameTimeKeepTheNewest()
	{
		var time = new FakeTime(Start);
		var memory = Memory(time);
		for (var i = 0; i < SharpieMemory.MaxFactsPerMember + 2; i++)
		{
			memory.RememberFact(1, $"Fact {i}", time.GetUtcNow());
		}

		var facts = memory.FactsAbout(1);
		await Assert.That(facts.Count).IsEqualTo(SharpieMemory.MaxFactsPerMember);
		await Assert.That(facts).DoesNotContain("Fact 0");
		await Assert.That(facts).Contains($"Fact {SharpieMemory.MaxFactsPerMember + 1}");
	}

	[Test]
	[Arguments("Runs SharpMUSH 1.1.3", false)]
	[Arguments("", true)]
	public async Task RememberTakesOneShortFact(string fact, bool isError)
	{
		var outcome = Tools(Memory(new FakeTime(Start))).Run(DocsTools.RememberMember, Input("fact", fact));

		await Assert.That(outcome.IsError).IsEqualTo(isError);
		await Assert.That(outcome.Remembered).IsEqualTo(isError ? null : fact);
	}

	[Test]
	public async Task RememberRefusesALongFact()
	{
		var outcome = Tools(Memory(new FakeTime(Start))).Run(DocsTools.RememberMember, Input("fact", new string('a', SharpieMemory.MaxFactCharacters + 1)));

		await Assert.That(outcome.IsError).IsTrue();
	}

	[Test]
	public async Task SharpieIsToldHowToUseWhatTheyRemember()
	{
		await Assert.That(SharpiePrompt.System).Contains("Helper note 12");
		await Assert.That(SharpiePrompt.System).Contains("<member_facts>");
		await Assert.That(SharpiePrompt.System).Contains("call remember_member");
	}
}
