namespace Sharpie;

/// <summary>Sharpie's settings, from the <c>Sharpie</c> section of appsettings.json or <c>Sharpie__*</c> environment variables.</summary>
public sealed class SharpieOptions
{
	/// <summary>The Discord server Sharpie answers in.</summary>
	public ulong GuildId { get; set; }

	/// <summary>The forum channel that holds one post per question.</summary>
	public ulong HelpForumId { get; set; }

	/// <summary>The role pinged when Sharpie hands a question to a person.</summary>
	public ulong HelperRoleId { get; set; }

	public string AnsweredTag { get; set; } = "Answered";
	public string NeedsPersonTag { get; set; } = "Needs a person";

	/// <summary>Where the docs checkouts, the index and the log live.</summary>
	public string DataPath { get; set; } = "data";

	public string Model { get; set; } = "claude-opus-5-5";
	public string Effort { get; set; } = "medium";

	public decimal MonthlyLimitUsd { get; set; } = 150m;
	public decimal DailyLimitUsd { get; set; } = 15m;
	public int QuestionsPerHour { get; set; } = 20;
	public int QuestionsPerDay { get; set; } = 100;

	/// <summary>How many questions Sharpie works on at once; later ones wait their turn.</summary>
	public int Concurrency { get; set; } = 3;

	/// <summary>Whether Sharpie adds its server sticker for the mood to a hand-over or a limit message. Answers carry none.</summary>
	public bool Stickers { get; set; } = true;

	/// <summary>Renew the one-hour prompt cache while the forum is quiet, so the next question reads it cheaply.</summary>
	public bool KeepCacheWarm { get; set; } = true;

	/// <summary>What an answer was expected to cost when the per-member limits were set.</summary>
	public decimal ReferenceCostUsd { get; set; } = 0.15m;

	/// <summary>How far cheaper answers may raise the per-member limits.</summary>
	public double MaxQuestionBoost { get; set; } = 3;

	/// <summary>Where the list of Helper notes is posted each week, for folding into the docs. 0 posts none.</summary>
	public ulong NotesChannelId { get; set; }

	/// <summary>
	/// Where each SharpMUSH release is announced, with its whole changelog section, over as many messages as it
	/// takes. In an announcement channel each message is published to the servers that follow it. 0 announces none.
	/// </summary>
	public ulong ReleaseChannelId { get; set; }

	/// <summary>
	/// A role the first message of each release announcement pings. 0 pings nobody. The role must be mentionable,
	/// or Sharpie needs Mention @everyone, @here and All Roles in the release channel; otherwise Discord drops the
	/// ping without an error.
	/// </summary>
	public ulong ReleaseRoleId { get; set; }

	/// <summary>How often Sharpie looks for a new release while <see cref="ReleaseChannelId"/> is set.</summary>
	public double ReleaseCheckMinutes { get; set; } = 10;

	public int LogRetentionDays { get; set; } = 30;
	public double IndexRefreshHours { get; set; } = 6;
	public int MaxQuestionCharacters { get; set; } = 4000;
	public int MaxAttachmentBytes { get; set; } = 50 * 1024;
}
