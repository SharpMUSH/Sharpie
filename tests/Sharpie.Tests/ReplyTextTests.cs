using Sharpie.Core.Replies;

namespace Sharpie.Tests;

public class ReplyTextTests
{
	[Test]
	[Arguments("https://sharpmush.com/guides/roles/", true)]
	[Arguments("https://mush.sharpmush.com/", true)]
	[Arguments("https://github.com/SharpMUSH/SharpMUSH/issues", true)]
	[Arguments("https://github.com/SharpMUSH", true)]
	[Arguments("https://github.com/SharpMUSHevil", false)]
	[Arguments("https://github.com/someone-else/evil", false)]
	[Arguments("https://sharpmush.com.evil.example/", false)]
	[Arguments("http://sharpmush.com/", false)]
	[Arguments("https://discord.gg/abc", false)]
	public async Task AllowsOnlySharpMushSites(string url, bool allowed) =>
		await Assert.That(ReplyText.IsAllowed(url)).IsEqualTo(allowed);

	[Test]
	public async Task RemovesForeignLinksAndKeepsOwnOnes()
	{
		var text = ReplyText.RemoveForeignLinks("See https://sharpmush.com/guides/roles/ and https://free-nitro.example/claim now.");

		await Assert.That(text).IsEqualTo("See https://sharpmush.com/guides/roles/ and [link removed] now.");
	}

	[Test]
	public async Task ShortRepliesStayWhole()
	{
		var parts = ReplyText.Split("Hello.\n\nSources: https://sharpmush.com/");

		await Assert.That(parts.Count).IsEqualTo(1);
		await Assert.That(parts[0]).IsEqualTo("Hello.\n\nSources: https://sharpmush.com/");
	}

	[Test]
	public async Task AnOpeningFenceLeavesRoomToCloseIt()
	{
		var text = new string('a', 1991) + "\nbbbb\n```\nx\n```";

		var parts = ReplyText.Split(text);

		foreach (var part in parts)
		{
			await Assert.That(part.Length).IsLessThanOrEqualTo(ReplyText.DiscordLimit);
			await Assert.That(part.Split("```").Length % 2).IsEqualTo(1);
		}
	}

	[Test]
	public async Task LongRepliesSplitUnderTheLimitAndReopenCodeBlocks()
	{
		var code = string.Join('\n', Enumerable.Range(0, 120).Select(i => $"&LINE`{i:000} me=@pemit %#=line {i}"));
		var text = $"Here is the code:\n```\n{code}\n```\nDone.";

		var parts = ReplyText.Split(text);

		await Assert.That(parts.Count).IsGreaterThan(1);
		foreach (var part in parts)
		{
			await Assert.That(part.Length).IsLessThanOrEqualTo(ReplyText.DiscordLimit);
			await Assert.That(part.Split("```").Length % 2).IsEqualTo(1);
		}

		await Assert.That(string.Join('\n', parts).Replace("\n```\n```\n", "\n")).Contains("&LINE`119");
	}

	[Test]
	public async Task OneHugeLineIsCut()
	{
		var parts = ReplyText.Split(new string('x', 5000));

		await Assert.That(parts.Count).IsEqualTo(3);
		await Assert.That(parts.Sum(p => p.Length)).IsEqualTo(5000);
	}

	[Test]
	[Arguments("Fixed it. (・`ω´・)", "Fixed it. (・\\`ω´・)")]
	[Arguments("(・`ω´・) Use `iter()` here.", "(・\\`ω´・) Use `iter()` here.")]
	[Arguments("Already escaped (・\\`ω´・)", "Already escaped (・\\`ω´・)")]
	[Arguments("Plain (￣ー￣) stays.", "Plain (￣ー￣) stays.")]
	[Arguments("Call `u(me/FN`X)` here.", "Call `u(me/FN`X)` here.")]
	[Arguments("```\nthink (・`ω´・)\n```", "```\nthink (・`ω´・)\n```")]
	public async Task EscapesBackticksInKaomoji(string reply, string expected) =>
		await Assert.That(ReplyText.EscapeKaomoji(reply)).IsEqualTo(expected);
}
