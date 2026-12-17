using Sharpie.Core.Announcements;

namespace Sharpie.Tests;

public class ReleaseNotesTests
{
	private const string Changelog = """
		# Changelog

		## [Unreleased]

		### Added

		- Not released yet.

		[Unreleased]: https://github.com/SharpMUSH/SharpMUSH/compare/v1.2.0...HEAD

		## [1.2.0] - 2026-12-10

		### Added

		- The sort type `keep` leaves a list in its own order.
		- Lore, the bundled `lore` package.

		### Fixed

		- Closing a character's sheet no longer crashes the page.

		[1.2.0]: https://github.com/SharpMUSH/SharpMUSH/compare/v1.1.6...v1.2.0

		## [1.1.6] - 2026-12-08

		### Fixed

		- Older.
		""";

	private static readonly Release V120 = new("v1.2.0", "https://github.com/SharpMUSH/SharpMUSH/releases/tag/v1.2.0", false, false,
		DateTimeOffset.Parse("2026-12-10T20:00:00Z"));

	[Test]
	public async Task ReadsOnlyTheVersionsSection()
	{
		var section = ReleaseNotes.Section(Changelog, "1.2.0");

		await Assert.That(section).IsEqualTo("""
			### Added

			- The sort type `keep` leaves a list in its own order.
			- Lore, the bundled `lore` package.

			### Fixed

			- Closing a character's sheet no longer crashes the page.
			""".TrimEnd());
	}

	[Test]
	public async Task AVersionWithNoSectionHasNone()
	{
		await Assert.That(ReleaseNotes.Section(Changelog, "9.9.9")).IsNull();
		await Assert.That(ReleaseNotes.Section(Changelog, "1.2")).IsNull();
	}

	[Test]
	public async Task TheAnnouncementOpensWithTheHeadingThenTheWholeSection()
	{
		var messages = ReleaseNotes.Messages(V120, ReleaseNotes.Section(Changelog, "1.2.0")!);

		await Assert.That(messages.Count).IsEqualTo(1);
		await Assert.That(messages[0]).IsEqualTo("""
			## SharpMUSH 1.2.0 is out
			2 added, 1 fixed
			Release notes: https://github.com/SharpMUSH/SharpMUSH/releases/tag/v1.2.0

			### Added

			- The sort type `keep` leaves a list in its own order.
			- Lore, the bundled `lore` package.

			### Fixed

			- Closing a character's sheet no longer crashes the page.
			""".TrimEnd());
	}

	[Test]
	public async Task AReleaseWithNoSectionIsAnnouncedWithItsHeadingAlone() =>
		await Assert.That(string.Join("|", ReleaseNotes.Messages(V120, ""))).IsEqualTo(
			"## SharpMUSH 1.2.0 is out\nRelease notes: https://github.com/SharpMUSH/SharpMUSH/releases/tag/v1.2.0");

	[Test]
	public async Task WithARoleTheFirstMessageOpensWithItsPing()
	{
		var messages = ReleaseNotes.Messages(V120, ReleaseNotes.Section(Changelog, "1.2.0")!, roleId: 123456789012345678);

		await Assert.That(messages[0]).StartsWith("<@&123456789012345678>\n## SharpMUSH 1.2.0 is out\n");
		await Assert.That(messages[0][(messages[0].IndexOf('\n') + 1)..])
			.IsEqualTo(ReleaseNotes.Messages(V120, ReleaseNotes.Section(Changelog, "1.2.0")!)[0]);
	}

	[Test]
	public async Task WithoutARoleNoMessagePingsAnyone() =>
		await Assert.That(ReleaseNotes.Messages(V120, ReleaseNotes.Section(Changelog, "1.2.0")!).Any(m => m.Contains("<@"))).IsFalse();

	[Test]
	public async Task WithARoleALongSectionStillSplitsIntoMessagesThatFitAndPingsOnce()
	{
		var entries = string.Join('\n', Enumerable.Range(1, 60).Select(n => $"- Entry {n} " + new string('x', 300)));
		var section = $"### Added\n\n{entries}";

		var parts = ReleaseNotes.Messages(V120, section, roleId: 42);

		await Assert.That(parts.Count).IsGreaterThan(1);
		await Assert.That(parts.All(part => part.Length <= ReleaseNotes.MessageLimit)).IsTrue();
		await Assert.That(parts[0]).StartsWith("<@&42>\n## SharpMUSH 1.2.0 is out\n");
		await Assert.That(parts.Count(part => part.Contains("<@&42>"))).IsEqualTo(1);
		await Assert.That(string.Join('\n', parts)).EndsWith(section);
	}

	[Test]
	public async Task AHeadingThatComesTwiceIsCountedOnce()
	{
		var counts = ReleaseNotes.Counts("### Changed\n\n- a\n\n### Added\n\n- b\n- c\n\n### Changed\n\n- d\n- e");

		await Assert.That(string.Join(", ", counts.Select(count => $"{count.Count} {count.Heading}"))).IsEqualTo("3 Changed, 2 Added");
	}

	[Test]
	public async Task ALongSectionIsSplitAtLinesIntoMessagesThatFit()
	{
		var entries = string.Join('\n', Enumerable.Range(1, 60).Select(n => $"- Entry {n} " + new string('x', 300)));
		var section = $"### Added\n\n{entries}";

		var parts = ReleaseNotes.Messages(V120, section);

		await Assert.That(parts.Count).IsGreaterThan(1);
		await Assert.That(parts[0].Length).IsGreaterThan(ReleaseNotes.MessageLimit - 320);
		await Assert.That(parts.All(part => part.Length <= ReleaseNotes.MessageLimit)).IsTrue();
		await Assert.That(parts[0]).StartsWith("## SharpMUSH 1.2.0 is out\n");
		await Assert.That(string.Join('\n', parts)).EndsWith(section);
	}

	[Test]
	public async Task OnlyEngineReleasesPublishedSinceAreAnnouncedOldestFirst()
	{
		var since = DateTimeOffset.Parse("2026-12-08T00:00:00Z");
		var releases = new Release[]
		{
			V120,
			new("v1.1.7", "u", false, false, DateTimeOffset.Parse("2026-12-09T00:00:00Z")),
			new("v1.1.6", "u", false, false, DateTimeOffset.Parse("2026-12-07T00:00:00Z")),
			new("v1.3.0-rc.1", "u", true, false, DateTimeOffset.Parse("2026-12-10T21:00:00Z")),
			new("plugin-nuget/v4.2.0", "u", false, false, DateTimeOffset.Parse("2026-12-10T22:00:00Z")),
			new("v1.4.0", "u", false, true, null),
		};

		var tags = string.Join(", ", ReleaseNotes.ToAnnounce(releases, since).Select(release => release.Tag));

		await Assert.That(tags).IsEqualTo("v1.1.7, v1.2.0");
	}

	[Test]
	public async Task ReadsTheReleasesApi()
	{
		const string json = """
			[
				{"tag_name": "v1.2.0", "html_url": "https://github.com/SharpMUSH/SharpMUSH/releases/tag/v1.2.0", "prerelease": false, "draft": false, "published_at": "2026-12-10T20:00:00Z"},
				{"tag_name": "v1.3.0", "html_url": "https://github.com/SharpMUSH/SharpMUSH/releases/tag/untagged-1", "prerelease": false, "draft": true, "published_at": null}
			]
			""";

		var releases = ReleaseNotes.Parse(json);

		await Assert.That(releases.Count).IsEqualTo(2);
		await Assert.That(releases[0]).IsEqualTo(V120);
		await Assert.That(releases[1].PublishedAt.HasValue).IsFalse();
	}
}
