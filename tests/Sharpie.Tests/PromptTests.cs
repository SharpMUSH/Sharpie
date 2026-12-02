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
	public async Task InstructionsAreTheSameEveryTime()
	{
		// The prompt cache matches byte for byte; anything that varies here (a date, a count) breaks it.
		await Assert.That(SharpiePrompt.System).IsEqualTo(SharpiePrompt.System);
		await Assert.That(SharpiePrompt.DocsMap("x")).IsEqualTo(SharpiePrompt.DocsMap("x"));
		await Assert.That(SharpiePrompt.System).DoesNotContain(DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}
}
