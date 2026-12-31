using Sharpie.Core.Corpus;
using Sharpie.Core.Answering;

namespace Sharpie.Tests;

public class PromptTests
{
	[Test]
	public async Task InstructionsCarryThePersonalityFirst()
	{
		await Assert.That(SharpiePrompt.Personality).StartsWith("# Who you are");
		await Assert.That(SharpiePrompt.System).StartsWith(SharpiePrompt.Personality.TrimEnd());
		await Assert.That(SharpiePrompt.System).Contains("they/them");
		await Assert.That(SharpiePrompt.System).Contains("# How you answer");
	}

	[Test]
	public async Task SharpieLooksLikeACatButDoesNotActLikeOne()
	{
		await Assert.That(SharpiePrompt.Personality).Contains("No cat mannerisms");
		await Assert.That(SharpiePrompt.Personality).DoesNotContain("*tail flick*");
		await Assert.That(SharpiePrompt.Personality).DoesNotContain("(=^");
	}

	[Test]
	public async Task SharpieIsCheekyAndJokesLessOnLongTopics()
	{
		await Assert.That(SharpiePrompt.Personality).Contains("You are cheeky");
		await Assert.That(SharpiePrompt.Personality).DoesNotContain("smug");
		await Assert.That(SharpiePrompt.Personality).Contains("The longer the topic, the less of the bit.");
	}

	[Test]
	public async Task SharpieDoesNotTalkAboutTheirOwnReading()
	{
		await Assert.That(SharpiePrompt.Personality).DoesNotContain("which you will mention");
		await Assert.That(SharpiePrompt.Personality).Contains("Talk about your own reading or certainty");
	}

	[Test]
	public async Task TheSoftcodeGuideComesBeforeTheDocsMap()
	{
		var reference = SharpiePrompt.Reference("- Page | https://sharpmush.com/", "Use backticks.");

		await Assert.That(reference).StartsWith("# Softcode guide\n\nUse backticks.");
		await Assert.That(reference.IndexOf("# Docs map", StringComparison.Ordinal)).IsGreaterThan(reference.IndexOf("Use backticks.", StringComparison.Ordinal));
		await Assert.That(SharpiePrompt.Reference("x", null)).IsEqualTo(SharpiePrompt.DocsMap("x"));
	}

	[Test]
	public async Task TheSoftcodeGuideAddressIsTheOneTheIndexGivesIt() =>
		await Assert.That(CorpusSource.GitHubUrl("SharpMUSH.Guide", "skills/writing-sharpmush-softcode/SKILL.md"))
			.IsEqualTo(SharpiePrompt.SoftcodeGuideUrl);

	[Test]
	public async Task SharpieIsToldHowDiscordFormatsSoftcode()
	{
		await Assert.That(SharpiePrompt.System).Contains("# Discord formatting");
		await Assert.That(SharpiePrompt.System).Contains("``CMD`SETRANK``");
		await Assert.That(SharpiePrompt.System).DoesNotContain(" CMD`SETRANK,");
	}

	[Test]
	public async Task SharpieIsToldToEditRatherThanRepeat()
	{
		await Assert.That(SharpiePrompt.System).Contains("call edit_answer with the whole corrected answer");
	}

	[Test]
	public async Task NoExampleKaomojiHasABacktick()
	{
		await Assert.That(SharpiePrompt.Personality).DoesNotContain("(・`ω´・)");
		await Assert.That(SharpiePrompt.Personality).Contains("Pick one without a backtick");
	}

	[Test]
	public async Task InstructionsAreTheSameEveryTime()
	{
		// The prompt cache matches byte for byte; anything that varies here (a date, a count) breaks it.
		await Assert.That(SharpiePrompt.System).IsEqualTo(SharpiePrompt.System);
		await Assert.That(SharpiePrompt.Reference("x", "guide")).IsEqualTo(SharpiePrompt.Reference("x", "guide"));
		await Assert.That(SharpiePrompt.System).DoesNotContain(DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}
}
