using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Options;
using Sharpie.Core.Answering;
using Sharpie.Core.Limits;
using Sharpie.Core.Memory;
using Sharpie.Core.Announcements;
using Sharpie.Core.Replies;

namespace Sharpie;

/// <summary>Sharpie on Discord: reads the help forum, answers, and hands questions to people.</summary>
public sealed class SharpieBot(
	IOptions<SharpieOptions> settings,
	IndexService index,
	Answerer answerer,
	SharpieLog log,
	SharpieMemory memory,
	MemberLimiter limiter,
	TimeProvider time,
	ILogger<SharpieBot> logger) : BackgroundService
{
	private const string SolvedButton = "sharpie:solved";
	private const string PersonButton = "sharpie:person";
	private const string SaveNoteCommand = "Save as Sharpie note";
	private const string NotesCommand = "sharpie-notes";
	private const string ForgetCommand = "forget-me";
	private const string HelpCommand = "help";
	private const string NoteModal = "sharpie:note:";
	private const int MaxNoteQuestionCharacters = 1000;
	private const int MaxNoteAnswerCharacters = 4000;

	/// <summary>
	/// Sharpie's replies carry no link previews: every answer ends in a Sources line, and a preview for each
	/// address would bury the answer under cards.
	/// </summary>
	private const MessageFlags NoLinkPreviews = MessageFlags.SuppressEmbeds;
	private const string ThumbsDown = "👎";
	private const int TranscriptMessages = 30;
	private const int TranscriptCharacters = 12_000;
	private const int MessageLimit = 2000;

	/// <summary>Room left for the question in a post Sharpie opens, after the line naming who asked where.</summary>
	public const int MaxOpenedQuestionCharacters = 1800;

	private static readonly HttpClient Attachments = new() { Timeout = TimeSpan.FromSeconds(10) };

	/// <summary>Reads SharpMUSH's releases, their changelogs and their images. GitHub's API refuses a request with no User-Agent.</summary>
	private static readonly HttpClient ReleaseFeed = new()
	{
		Timeout = TimeSpan.FromSeconds(30),
		DefaultRequestHeaders = { UserAgent = { new ProductInfoHeaderValue("Sharpie", "1.0") } },
	};

	private readonly SharpieOptions options = settings.Value;
	private readonly SemaphoreSlim working = new(settings.Value.Concurrency);
	private readonly ConcurrentDictionary<ulong, SemaphoreSlim> posts = new();
	private readonly SpendLimits spendLimits = new(settings.Value.MonthlyLimitUsd, settings.Value.DailyLimitUsd);
	private readonly DiscordSocketClient client = new(new DiscordSocketConfig
	{
		GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessageReactions
			| GatewayIntents.MessageContent | GatewayIntents.GuildEmojis, // emoji and stickers
		LogLevel = LogSeverity.Info,
	});

	private CancellationToken stopping;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		stopping = stoppingToken;
		client.Log += message =>
		{
			logger.Log(message.Severity switch
			{
				LogSeverity.Critical => LogLevel.Critical,
				LogSeverity.Error => LogLevel.Error,
				LogSeverity.Warning => LogLevel.Warning,
				LogSeverity.Info => LogLevel.Information,
				_ => LogLevel.Debug,
			}, message.Exception, "{Source}: {Message}", message.Source, message.Message);
			return Task.CompletedTask;
		};
		client.Ready += RegisterCommandsAsync;
		client.MessageReceived += message => Detach(() => OnMessageAsync(message));
		client.SlashCommandExecuted += command => Detach(() => command.CommandName switch
		{
			NotesCommand => OnNotesCommandAsync(command),
			HelpCommand => OnHelpCommandAsync(command),
			ForgetCommand => OnForgetAsync(command),
			_ => OnAskAsync(command),
		});
		client.MessageCommandExecuted += command => Detach(() => OnSaveNoteAsync(command));
		client.ModalSubmitted += modal => Detach(() => OnNoteModalAsync(modal));
		client.ButtonExecuted += button => Detach(() => OnButtonAsync(button));
		client.ReactionAdded += (message, channel, reaction) => Detach(() => OnReactionAsync(message, channel, reaction));

		await index.Ready.WaitAsync(stoppingToken);
		await client.LoginAsync(TokenType.Bot, Secrets.Required("DISCORD_TOKEN"));
		await client.StartAsync();
		_ = Task.Run(() => WatchReleasesAsync(stoppingToken), stoppingToken);

		using var purge = new PeriodicTimer(TimeSpan.FromHours(6), time);
		do
		{
			log.Purge(TimeSpan.FromDays(options.LogRetentionDays));
			memory.Purge();
			try
			{
				await PostWeeklyNotesAsync();
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				logger.LogError(e, "Posting the weekly notes list failed");
			}
		}
		while (await purge.WaitForNextTickAsync(stoppingToken));
	}

	public override async Task StopAsync(CancellationToken cancellationToken)
	{
		await client.StopAsync();
		await base.StopAsync(cancellationToken);
	}

	/// <summary>Runs a handler off the gateway's thread, so a slow answer never holds up other events.</summary>
	private Task Detach(Func<Task> handler)
	{
		_ = Task.Run(async () =>
		{
			try
			{
				await handler();
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				logger.LogError(e, "A Discord event handler failed");
			}
		}, stopping);
		return Task.CompletedTask;
	}

	private async Task RegisterCommandsAsync()
	{
		var guild = client.GetGuild(options.GuildId);
		if (guild is null)
		{
			logger.LogError("Sharpie is not in the server {Guild}; check Sharpie__GuildId and the invite", options.GuildId);
			return;
		}

		await guild.CreateApplicationCommandAsync(new SlashCommandBuilder()
			.WithName("ask")
			.WithDescription("Ask Sharpie a SharpMUSH question. It opens a post in the help forum.")
			.AddOption("question", ApplicationCommandOptionType.String, "Your question", isRequired: true, maxLength: MaxOpenedQuestionCharacters)
			.Build());
		await guild.CreateApplicationCommandAsync(new MessageCommandBuilder().WithName(SaveNoteCommand).Build());
		await guild.CreateApplicationCommandAsync(new SlashCommandBuilder()
			.WithName(NotesCommand)
			.WithDescription("Helpers: list the notes Sharpie answers from, or retire one the docs now cover.")
			.AddOption("retire", ApplicationCommandOptionType.Integer, "The number of a note to stop using", isRequired: false, minValue: 1)
			.Build());
		await guild.CreateApplicationCommandAsync(new SlashCommandBuilder()
			.WithName(ForgetCommand)
			.WithDescription("Make Sharpie forget what you told them about your game.")
			.Build());
		await guild.CreateApplicationCommandAsync(new SlashCommandBuilder()
			.WithName(HelpCommand)
			.WithDescription("Sharpie reads a help topic, and says how it fits what this channel is talking about.")
			.AddOption("topic", ApplicationCommandOptionType.String, "A help topic, as in the game: iter(), @dolist, substitutions", isRequired: false, maxLength: ChannelCall.MaxTopicCharacters)
			.Build());
		logger.LogInformation("Registered /ask, /{Help}, /{Notes}, /{Forget} and \"{SaveNote}\" in {Guild}", HelpCommand, NotesCommand, ForgetCommand, SaveNoteCommand, guild.Name);

		var moods = Enum.GetValues<SharpieFace>().Where(face => guild.Stickers.Any(s => face.IsSticker(s.Name))).ToList();
		logger.LogInformation("Stickers found: {Stickers}; moods with a sticker: {Moods}",
			guild.Stickers.Count == 0 ? "none" : string.Join(", ", guild.Stickers.Select(s => s.Name)),
			moods.Count == 0 ? "none" : string.Join(", ", moods));
	}

	private SocketForumChannel? HelpForum => client.GetGuild(options.GuildId)?.GetForumChannel(options.HelpForumId);

	private bool InHelpForum(IChannel channel) => channel is SocketThreadChannel { ParentChannel.Id: var parent } && parent == options.HelpForumId;

	private async Task OnMessageAsync(SocketMessage message)
	{
		if (message is not SocketUserMessage userMessage || message.Author.IsBot || message.Author.IsWebhook
			|| message.Channel is not SocketGuildChannel { Guild.Id: var guildId } || guildId != options.GuildId)
		{
			return;
		}

		// In a help post, @help is a question like any other, so a Helper's reply still keeps Sharpie out.
		var mentioned = message.MentionedUsers.Any(u => u.Id == client.CurrentUser.Id);
		if (InHelpForum(message.Channel))
		{
			var thread = (SocketThreadChannel)message.Channel;
			if (await ShouldAnswerAsync(thread, userMessage, mentioned))
			{
				await AnswerInPostAsync(thread, userMessage, message.Author, userMessage.Timestamp);
			}

			return;
		}

		if (ChannelCall.Topic(message.Content) is { } topic)
		{
			await OnChannelCallAsync(userMessage, HelpAsk(topic, message.Author.Id));
			return;
		}

		if (mentioned)
		{
			var said = message.Content.Replace(client.CurrentUser.Mention, "").Replace($"<@!{client.CurrentUser.Id}>", "").Trim();
			if (said.Length > options.MaxQuestionCharacters)
			{
				await userMessage.ReplyAsync(TooLong(options.MaxQuestionCharacters), allowedMentions: AllowedMentions.None);
				return;
			}

			await OnChannelCallAsync(userMessage, new ChannelAsk(
				said.Length == 0 ? "[mention]" : said,
				"`/ask` opens a post a Helper can pick up.",
				"I've nothing useful to add here. `/ask` opens a post a Helper can pick up.",
				(channel, talk) => ChannelCall.MentionRequest(said, channel, talk, memory.FactsAbout(message.Author.Id))));
		}
	}

	/// <summary>
	/// Sharpie answers the opening message of a post and follow-ups after it, until the post is handed to a
	/// person or a Helper replies. After that it answers only when someone @mentions it.
	/// </summary>
	private async Task<bool> ShouldAnswerAsync(SocketThreadChannel thread, SocketUserMessage message, bool mentioned)
	{
		if (mentioned)
		{
			return true;
		}

		if (await IsHelperAsync(thread.Guild, message.Author.Id))
		{
			return false;
		}

		if (message.Id == thread.Id)
		{
			return true;
		}

		if (log.WasHandedOver(thread.Id))
		{
			return false;
		}

		if (NeedsPersonTagId() is { } needsPerson && thread.AppliedTags.Contains(needsPerson))
		{
			return false;
		}

		var recent = (await thread.GetMessagesAsync(TranscriptMessages).FlattenAsync()).OrderBy(m => m.Id).ToList();
		var lastSharpie = recent.LastOrDefault(m => m.Author.Id == client.CurrentUser.Id)?.Id ?? 0;
		foreach (var later in recent.Where(m => m.Id > lastSharpie && m.Id != message.Id && !m.Author.IsBot))
		{
			if (await IsHelperAsync(thread.Guild, later.Author.Id))
			{
				return false;
			}
		}

		return true;
	}

	private async Task<bool> IsHelperAsync(SocketGuild guild, ulong member) =>
		await ((IGuild)guild).GetUserAsync(member) is { } user && user.RoleIds.Contains(options.HelperRoleId);

	private async Task OnAskAsync(SocketSlashCommand command)
	{
		if (command.CommandName != "ask")
		{
			return;
		}

		await command.DeferAsync(ephemeral: true);
		var question = command.Data.Options.FirstOrDefault(o => o.Name == "question")?.Value as string ?? "";
		if (!FitsInPost(command.User, command.Channel, question))
		{
			await command.FollowupAsync(TooManyLines, ephemeral: true);
			return;
		}

		var post = await OpenPostAsync(command.User, command.Channel, question, command.CreatedAt);
		await command.FollowupAsync(post is null
			? "I couldn't open a post in the help forum. Please open one there yourself."
			: $"I opened a post for your question: {post.Mention}", ephemeral: true);
	}

	/// <summary>
	/// The first message of a post opened for a question asked elsewhere. Quoting adds two characters a line,
	/// so a question of many short lines can be under the question limit and still too long for one message.
	/// </summary>
	private static string PostOpening(IUser asker, IChannel from, string question) =>
		$"{asker.Mention} asked in <#{from.Id}>:\n{Quote(question)}";

	private static bool FitsInPost(IUser asker, IChannel from, string question) =>
		PostOpening(asker, from, question).Length <= MessageLimit;

	/// <summary>
	/// Opens a help forum post for a question asked elsewhere, and answers it there. <paramref name="askedAt"/>
	/// is when the member asked, which the post's own first message comes after.
	/// </summary>
	private async Task<SocketThreadChannel?> OpenPostAsync(IUser asker, IChannel from, string question, DateTimeOffset askedAt)
	{
		if (HelpForum is not { } forum || question.Trim().Length == 0)
		{
			return null;
		}

		var text = PostOpening(asker, from, question);
		if (text.Length > MessageLimit)
		{
			return null;
		}

		var title = question.ReplaceLineEndings(" ").Trim();
		title = title.Length > 90 ? title[..87] + "…" : title;
		var post = await forum.CreatePostAsync(title, ThreadArchiveDuration.OneWeek, text: text, allowedMentions: AllowedMentions.None);
		log.RecordAsker(post.Id, asker.Id);

		var thread = await CachedThreadAsync(post.Id);
		if (thread is not null && await post.GetMessageAsync(post.Id) is IUserMessage starter)
		{
			await AnswerInPostAsync(thread, starter, asker, askedAt);
		}

		return thread;
	}

	/// <summary>A post Sharpie just created, once the gateway has told it about the post: up to five seconds.</summary>
	private async Task<SocketThreadChannel?> CachedThreadAsync(ulong id)
	{
		for (var wait = 0; wait < 20; wait++)
		{
			if (client.GetChannel(id) is SocketThreadChannel thread)
			{
				return thread;
			}

			await Task.Delay(TimeSpan.FromMilliseconds(250), time, stopping);
		}

		logger.LogWarning("Post {Thread} never reached the gateway cache; it was not answered", id);
		return null;
	}

	private const string TooManyLines =
		"Quoted into a post, that's too long for one message! Use fewer line breaks, or open a post in the help forum and attach long code as a text file.";

	private static string TooLong(int limit) =>
		$"That's a lot to read at once! Could you trim it to {limit:N0} characters? Attach long code as a text file instead.";

	/// <summary>Answers one message of a post. Messages of the same post are answered one at a time, in order.</summary>
	private async Task AnswerInPostAsync(SocketThreadChannel thread, IUserMessage trigger, IUser asker, DateTimeOffset askedAt)
	{
		var post = posts.GetOrAdd(thread.Id, _ => new SemaphoreSlim(1));
		await post.WaitAsync(stopping);
		try
		{
			await AnswerOneAsync(thread, trigger, asker, askedAt);
		}
		finally
		{
			post.Release();
		}
	}

	private async Task AnswerOneAsync(SocketThreadChannel thread, IUserMessage trigger, IUser asker, DateTimeOffset askedAt)
	{
		var guild = thread.Guild;
		if (trigger.Content.Length > options.MaxQuestionCharacters)
		{
			await trigger.ReplyAsync(TooLong(options.MaxQuestionCharacters), allowedMentions: AllowedMentions.None);
			return;
		}

		if (limiter.TryAsk(asker.Id) is { } again)
		{
			await ReactAsync(guild, trigger, SharpieFace.Annoyed);
			await trigger.ReplyAsync($"You've asked me a lot today. I can take your next question <t:{again.ToUnixTimeSeconds()}:R>; a Helper can still answer here.",
				allowedMentions: AllowedMentions.None, stickers: Sticker(guild, SharpieFace.Annoyed));
			return;
		}

		if (log.OverLimit(spendLimits))
		{
			await HandOverAsync(thread, trigger, "Sharpie has used up its answering budget for now.",
				"I'm resting for now, so a person will answer this one.", SharpieFace.Sleepy);
			return;
		}

		await working.WaitAsync(stopping);
		try
		{
			// A question that waited for its turn may find the budget spent by the ones before it.
			if (log.OverLimit(spendLimits))
			{
				await HandOverAsync(thread, trigger, "Sharpie has used up its answering budget for now.",
					"I'm resting for now, so a person will answer this one.", SharpieFace.Sleepy);
				return;
			}

			await ReactAsync(guild, trigger, SharpieFace.Thinking);
			using var typing = thread.EnterTypingState();
			var (question, oldest) = await TranscriptAsync(thread, trigger, memory.FactsAbout(asker.Id));
			// A fact can come from anything Sharpie read: the question, the post's title, or an older message.
			var heardAt = new[] { askedAt, oldest, thread.CreatedAt }.Min();
			Answer answer;
			try
			{
				answer = await answerer.AnswerAsync(question, async stage =>
				{
					if (stage == AnswerStage.ThinkingHard)
					{
						await UnreactAsync(guild, trigger, SharpieFace.Thinking);
						await ReactAsync(guild, trigger, SharpieFace.Sweat);
					}
				}, log.RecordSpend, stopping);
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				logger.LogError(e, "Answering in post {Thread} failed", thread.Id);
				await ClearWorkingAsync(guild, trigger);
				await HandOverAsync(thread, trigger, "Sharpie could not reach Claude.",
					"I can't think straight right now, so a person will answer this one.", SharpieFace.Sleepy);
				return;
			}

			await ClearWorkingAsync(guild, trigger);
			foreach (var fact in answer.Remembered)
			{
				memory.RememberFact(asker.Id, fact, heardAt);
			}

			if (answer is { EditedAnswer: { } corrected, HandedOver: false })
			{
				var edited = await EditLastAnswerAsync(thread, trigger, corrected, answer.Text);
				log.RecordAnswer(thread.Id, edited?.Id ?? 0, asker.Username, question, $"[Edited]\n{corrected}\n\n{answer.Text}", null, answer.CostUsd);
				await ReactAsync(guild, trigger, SharpieFace.Smug);
				return;
			}

			var posted = await PostReplyAsync(thread, trigger, answer);
			log.RecordAnswer(thread.Id, posted?.Id ?? 0, asker.Username, question, answer.Text, answer.HandOverReason, answer.CostUsd);
			if (answer.HandedOver)
			{
				await HandOverAsync(thread, trigger, answer.HandOverReason!, null, SharpieFace.Confused);
			}
			else
			{
				await ReactAsync(guild, trigger, SharpieFace.Smug);
			}
		}
		finally
		{
			working.Release();
		}
	}

	/// <summary>Where a channel call came from, and how to reply to it.</summary>
	/// <param name="Trigger">The message that called Sharpie, which gets the mood reactions; null for <c>/help</c>.</param>
	/// <param name="Send">Posts one part of the reply: the first part, or a later one, with a sticker or none.</param>
	private sealed record Caller(SocketGuild Guild, IMessageChannel Channel, IUser Asker, IUserMessage? Trigger,
		Func<string, bool, ISticker[]?, Task<IUserMessage>> Send)
	{
		public static Caller Replying(SocketGuild guild, IUserMessage trigger) =>
			new(guild, trigger.Channel, trigger.Author, trigger, (text, first, stickers) => first
				? ReplyOrSendAsync(trigger, text, stickers)
				: SendAsync(trigger.Channel, text, stickers));

		/// <summary>
		/// A reply to the message, or, where Sharpie may not read the channel's history (which a reply needs), a
		/// plain message that names the member instead.
		/// </summary>
		public static async Task<IUserMessage> ReplyOrSendAsync(IUserMessage trigger, string text, ISticker[]? stickers)
		{
			try
			{
				return await trigger.ReplyAsync(text, allowedMentions: AllowedMentions.None, stickers: stickers, flags: NoLinkPreviews);
			}
			catch (Discord.Net.HttpException)
			{
				var named = $"{trigger.Author.Mention} {text}";
				return await SendAsync(trigger.Channel, named.Length <= ReplyText.DiscordLimit ? named : text, stickers);
			}
		}

		private static async Task<IUserMessage> SendAsync(IMessageChannel channel, string text, ISticker[]? stickers) =>
			await channel.SendMessageAsync(text, allowedMentions: AllowedMentions.None, stickers: stickers, flags: NoLinkPreviews);
	}

	/// <summary>What a channel call asks for.</summary>
	/// <param name="Logged">What the log keeps as the question.</param>
	/// <param name="Instead">Where the member can turn while Sharpie can't answer.</param>
	/// <param name="Empty">The reply when Sharpie wrote nothing.</param>
	/// <param name="Request">The request, given the channel's name and recent talk.</param>
	private sealed record ChannelAsk(string Logged, string Instead, string Empty, Func<string, string, string> Request);

	private ChannelAsk HelpAsk(string topic, ulong asker) => new(
		$"help {topic}",
		$"{InGame(topic)} in the game has the entry.",
		$"I couldn't find {InGame(topic)} in the docs. `/ask` opens a post a Helper can pick up.",
		(channel, talk) => ChannelCall.HelpRequest(topic, index.Index.HelpEntry(topic), channel, talk, memory.FactsAbout(asker)));

	/// <summary>Why a channel call can't be answered now, with the mood to show, or null when it can.</summary>
	private (string Text, SharpieFace Face)? Refusal(ulong asker, ChannelAsk ask) =>
		limiter.TryAsk(asker) is { } again
			? ($"You've asked me a lot today. I can take your next one <t:{again.ToUnixTimeSeconds()}:R>. Until then, {ask.Instead}", SharpieFace.Annoyed)
			: log.OverLimit(spendLimits)
				? ($"I'm resting for now. {ask.Instead}", SharpieFace.Sleepy)
				: null;

	/// <summary><c>@help</c>, or a mention outside the help forum: answered in the channel, under the message.</summary>
	private async Task OnChannelCallAsync(SocketUserMessage trigger, ChannelAsk ask)
	{
		var guild = ((SocketGuildChannel)trigger.Channel).Guild;
		if (Refusal(trigger.Author.Id, ask) is { } refused)
		{
			await ReactAsync(guild, trigger, refused.Face);
			await Caller.ReplyOrSendAsync(trigger, refused.Text, Sticker(guild, refused.Face));
			return;
		}

		await AnswerInChannelAsync(Caller.Replying(guild, trigger), ask);
	}

	/// <summary><c>/help</c>: the same as <c>@help</c>. A refusal is shown only to the member; the answer is public.</summary>
	private async Task OnHelpCommandAsync(SocketSlashCommand command)
	{
		if (command.GuildId is not { } guildId || client.GetGuild(guildId) is not { } guild || command.Channel is not { } channel)
		{
			await command.RespondAsync("Use /help in a channel of the SharpMUSH server.", ephemeral: true);
			return;
		}

		var topic = ChannelCall.Topic("@help " + (command.Data.Options.FirstOrDefault(o => o.Name == "topic")?.Value as string ?? ""))!;
		var ask = HelpAsk(topic, command.User.Id);
		if (Refusal(command.User.Id, ask) is { } refused)
		{
			await command.RespondAsync(refused.Text, ephemeral: true, allowedMentions: AllowedMentions.None);
			return;
		}

		await command.DeferAsync();
		await AnswerInChannelAsync(new Caller(guild, channel, command.User, null,
			async (text, _, _) => await command.FollowupAsync(text, allowedMentions: AllowedMentions.None, flags: NoLinkPreviews)), ask);
	}

	/// <summary>
	/// Answers a channel call where it was made, with the channel's recent talk as context. It counts against
	/// the same limits as a question. It hands nothing to the Helpers, and keeps no member facts, since the talk
	/// it reads is mostly other people's.
	/// </summary>
	private async Task AnswerInChannelAsync(Caller caller, ChannelAsk ask)
	{
		var (guild, channel, asker, trigger, send) = caller;
		await working.WaitAsync(stopping);
		try
		{
			// A call that waited for its turn may find the budget spent by the ones before it.
			if (log.OverLimit(spendLimits))
			{
				await ReactAsync(guild, trigger, SharpieFace.Sleepy);
				await send($"I'm resting for now. {ask.Instead}", true, Sticker(guild, SharpieFace.Sleepy));
				return;
			}

			await ReactAsync(guild, trigger, SharpieFace.Thinking);
			using var typing = trigger is null ? null : channel.EnterTypingState();
			Answer answer;
			try
			{
				var request = ask.Request(channel.Name, ChannelCall.Conversation(await ChannelTalkAsync(channel, trigger?.Id)));
				answer = await answerer.AnswerAsync(request, async stage =>
				{
					if (stage == AnswerStage.ThinkingHard)
					{
						await UnreactAsync(guild, trigger, SharpieFace.Thinking);
						await ReactAsync(guild, trigger, SharpieFace.Sweat);
					}
				}, log.RecordSpend, stopping);
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				logger.LogError(e, "Answering {Ask} in channel {Channel} failed", ask.Logged, channel.Id);
				await ClearWorkingAsync(guild, trigger);
				await ReactAsync(guild, trigger, SharpieFace.Sleepy);
				await send($"I can't think straight right now. {ask.Instead}", true, null);
				return;
			}

			await ClearWorkingAsync(guild, trigger);
			var written = answer.EditedAnswer ?? answer.Text;
			var text = written.Length > 0 ? ReplyText.RemoveForeignLinks(written) : ask.Empty;
			IUserMessage? last = null;
			var parts = ReplyText.Split(text);
			for (var i = 0; i < parts.Count; i++)
			{
				last = await send(parts[i], i == 0, i == parts.Count - 1 ? Sticker(guild, SharpieFace.Smug) : null);
			}

			// The log keeps the call, not the channel's talk: that is other members' words, not a question to review.
			log.RecordAnswer(channel.Id, last?.Id ?? 0, asker.Username, ask.Logged, text, answer.HandOverReason, answer.CostUsd);
			await ReactAsync(guild, trigger, written.Length > 0 ? SharpieFace.Smug : SharpieFace.Confused);
		}
		finally
		{
			working.Release();
		}
	}

	/// <summary>The in-game command for a topic, as inline code that survives a backtick in the topic.</summary>
	private static string InGame(string topic) => topic.Contains('`') ? $"`` help {topic} ``" : $"`help {topic}`";

	/// <summary>
	/// The channel's messages before a channel call, oldest first: before the calling message, or the latest
	/// for <c>/help</c>. Without Read Message History there are none, and Sharpie answers without them.
	/// </summary>
	private async Task<IReadOnlyList<ChannelCall.Line>> ChannelTalkAsync(IMessageChannel channel, ulong? before)
	{
		try
		{
			var messages = before is { } id
				? await channel.GetMessagesAsync(id, Direction.Before, TranscriptMessages).FlattenAsync()
				: await channel.GetMessagesAsync(TranscriptMessages).FlattenAsync();
			return messages
				.OrderBy(m => m.Id)
				.Select(m => new ChannelCall.Line(
					m.Author.Id == client.CurrentUser.Id ? "Sharpie (you)" : (m.Author as IGuildUser)?.DisplayName ?? m.Author.GlobalName ?? m.Author.Username,
					m.Content))
				.ToList();
		}
		catch (Discord.Net.HttpException e)
		{
			logger.LogWarning(e, "Could not read the talk in channel {Channel} for help; Sharpie needs Read Message History there", channel.Id);
			return [];
		}
	}

	/// <summary>
	/// The post as Sharpie reads it: its title, then its recent messages in order, with text attachments. The
	/// message to answer is marked, and is always kept, even when older messages are dropped to fit. Also returns
	/// the time of the oldest message read, which a fact learned from the answer dates from.
	/// </summary>
	private async Task<(string Transcript, DateTimeOffset Oldest)> TranscriptAsync(SocketThreadChannel thread, IUserMessage trigger, IReadOnlyList<string> facts)
	{
		var messages = (await thread.GetMessagesAsync(trigger.Id, Direction.Before, TranscriptMessages - 1).FlattenAsync())
			.OrderBy(m => m.Id)
			.Append(trigger)
			.ToList();
		var lines = new List<string>();
		foreach (var message in messages)
		{
			var who = message.Author.Id == client.CurrentUser.Id
				? "Sharpie (you)"
				: (message.Author as IGuildUser)?.DisplayName ?? message.Author.GlobalName ?? message.Author.Username;
			var text = new StringBuilder(message.Content);
			foreach (var attachment in message.Attachments.Where(IsReadableText))
			{
				text.Append($"\n[Attached {attachment.Filename}]\n").Append(await ReadAttachmentAsync(attachment));
			}

			lines.Add(message.Id == trigger.Id ? $"[Answer this] {who}: {text}" : $"{who}: {text}");
		}

		const string cut = "\n[The attachment continues past this point; it was cut to fit.]";
		var answerThis = lines[^1];
		if (answerThis.Length > TranscriptCharacters)
		{
			answerThis = answerThis[..(TranscriptCharacters - cut.Length)] + cut;
		}

		var transcript = new StringBuilder(answerThis);
		for (var i = lines.Count - 2; i >= 0 && transcript.Length + lines[i].Length + 2 <= TranscriptCharacters; i--)
		{
			transcript.Insert(0, lines[i] + "\n\n");
		}

		var known = facts.Count == 0
			? ""
			: "<member_facts>\n" + string.Join('\n', facts.Select(f => "- " + f)) + "\n</member_facts>\n\n";
		return ($"""
			A member asked in the SharpMUSH #sharpie-help forum. Reply to the message marked [Answer this].

			{known}<post title="{thread.Name.Replace("\"", "'")}">
			{transcript.ToString().Trim()}
			</post>
			""", messages.Min(m => m.Timestamp));
	}

	private static bool IsReadableText(IAttachment attachment) =>
		(attachment.ContentType?.StartsWith("text/", StringComparison.Ordinal) ?? false)
		|| attachment.Filename.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
		|| attachment.Filename.EndsWith(".mush", StringComparison.OrdinalIgnoreCase)
		|| attachment.Filename.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

	/// <summary>A text attachment, cut at the size limit, or a note saying why it could not be read.</summary>
	private async Task<string> ReadAttachmentAsync(IAttachment attachment)
	{
		// HttpClient.Timeout stops at the headers when the body is streamed, so the whole read gets its own limit.
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
		limit.CancelAfter(TimeSpan.FromSeconds(10));
		try
		{
			using var response = await Attachments.GetAsync(attachment.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
			response.EnsureSuccessStatusCode();
			await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
			var buffer = new byte[options.MaxAttachmentBytes];
			var read = 0;
			while (read < buffer.Length && await stream.ReadAsync(buffer.AsMemory(read), limit.Token) is var n and > 0)
			{
				read += n;
			}

			var text = Encoding.UTF8.GetString(buffer, 0, read);
			return attachment.Size > read ? text + $"\n[The attachment continues; only the first {read:N0} bytes were read.]" : text;
		}
		catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !stopping.IsCancellationRequested))
		{
			return "[The attachment could not be read.]";
		}
	}

	private async Task<IUserMessage?> PostReplyAsync(SocketThreadChannel thread, IUserMessage trigger, Answer answer)
	{
		var text = answer.Text.Length > 0
			? ReplyText.RemoveForeignLinks(answer.Text)
			: "I couldn't find this in the docs, so I've asked a Helper to take a look.";
		var parts = ReplyText.Split(text);
		IUserMessage? last = null;
		for (var i = 0; i < parts.Count; i++)
		{
			var buttons = i == parts.Count - 1 && !answer.HandedOver
				? new ComponentBuilder()
					.WithButton("Solved", SolvedButton, ButtonStyle.Success)
					.WithButton("Get a person", PersonButton, ButtonStyle.Secondary)
					.Build()
				: null;
			var stickers = i == parts.Count - 1 && !answer.HandedOver ? Sticker(thread.Guild, SharpieFace.Smug) : null;
			last = i == 0
				? await trigger.ReplyAsync(parts[i], allowedMentions: AllowedMentions.None, components: buttons, stickers: stickers, flags: NoLinkPreviews)
				: await thread.SendMessageAsync(parts[i], allowedMentions: AllowedMentions.None, components: buttons, stickers: stickers, flags: NoLinkPreviews);
		}

		return last;
	}

	/// <summary>
	/// Replaces Sharpie's most recent answer in the post with the corrected one, keeping its buttons, and says in
	/// a new reply that it was edited, with a link to it. An answer that was split over several messages, or
	/// that is gone, cannot be edited in place, so the correction is posted as a new answer instead.
	/// </summary>
	private async Task<IUserMessage?> EditLastAnswerAsync(SocketThreadChannel thread, IUserMessage trigger, string corrected, string note)
	{
		corrected = ReplyText.RemoveForeignLinks(corrected);
		note = ReplyText.RemoveForeignLinks(note);
		var recent = await thread.GetMessagesAsync(trigger.Id, Direction.Before, TranscriptMessages).FlattenAsync();
		var last = recent
			.OfType<IUserMessage>()
			.Where(m => m.Author.Id == client.CurrentUser.Id && m.Components.OfType<ActionRowComponent>().SelectMany(row => row.Components).OfType<ButtonComponent>().Any(b => b.CustomId == SolvedButton))
			.MaxBy(m => m.Id);
		// The first part of an answer replies to the question; a last part that is not a reply had parts before it.
		if (last is { Reference: not null } && ReplyText.Split(corrected) is [var single])
		{
			await last.ModifyAsync(m =>
			{
				m.Content = single;
				m.Flags = NoLinkPreviews;
			});
			var text = $"Edited my answer: {last.GetJumpUrl()}" + (note.Length > 0 ? $"\n{note}" : "");
			await trigger.ReplyAsync(ReplyText.Split(text)[0], allowedMentions: AllowedMentions.None, flags: NoLinkPreviews);
			return last;
		}

		return await PostReplyAsync(thread, trigger, new Answer(corrected, null, 0, []));
	}

	/// <summary>Tags the post for a person and pings the Helper role, with Sharpie's reason.</summary>
	private async Task HandOverAsync(SocketThreadChannel thread, IUserMessage trigger, string reason, string? reply, SharpieFace face)
	{
		log.RecordHandOver(thread.Id);
		reason = ReplyText.RemoveForeignLinks(reason);
		await ReactAsync(thread.Guild, trigger, face);
		await AddTagAsync(thread, NeedsPersonTagId());
		var text = new StringBuilder();
		if (reply is not null)
		{
			text.Append(reply).Append("\n\n");
		}

		text.Append($"<@&{options.HelperRoleId}> Sharpie handed this over: {reason}");
		await thread.SendMessageAsync(text.ToString(), allowedMentions: new AllowedMentions { RoleIds = [options.HelperRoleId] },
			stickers: Sticker(thread.Guild, face), flags: NoLinkPreviews);
	}

	/// <summary>A Helper saves a message in a help post as a note, after checking it in a form.</summary>
	private async Task OnSaveNoteAsync(SocketMessageCommand command)
	{
		if (command.CommandName != SaveNoteCommand)
		{
			return;
		}

		if (command.Channel is not SocketThreadChannel thread || !InHelpForum(thread))
		{
			await command.RespondAsync("Notes come from posts in the help forum.", ephemeral: true);
			return;
		}

		if (!await IsHelperAsync(thread.Guild, command.User.Id))
		{
			await command.RespondAsync("Only Helpers can save notes for Sharpie.", ephemeral: true);
			return;
		}

		var opening = await thread.GetMessageAsync(thread.Id);
		var question = Cut($"{thread.Name}\n\n{opening?.Content}".Trim(), MaxNoteQuestionCharacters);
		var answer = Cut(command.Data.Message.Content, MaxNoteAnswerCharacters);
		var form = new ModalBuilder()
			.WithTitle(SaveNoteCommand)
			.WithCustomId(NoteModal + thread.Id)
			.AddTextInput("Question", "question", TextInputStyle.Paragraph, maxLength: MaxNoteQuestionCharacters, required: true, value: question)
			.AddTextInput("Answer, as Sharpie should use it", "answer", TextInputStyle.Paragraph, maxLength: MaxNoteAnswerCharacters, required: true, value: answer);
		await command.RespondWithModalAsync(form.Build());
	}

	private async Task OnNoteModalAsync(SocketModal modal)
	{
		if (!modal.Data.CustomId.StartsWith(NoteModal, StringComparison.Ordinal))
		{
			return;
		}

		if (modal.Channel is not SocketThreadChannel thread || !InHelpForum(thread) || !await IsHelperAsync(thread.Guild, modal.User.Id))
		{
			await modal.RespondAsync("Only Helpers can save notes for Sharpie.", ephemeral: true);
			return;
		}

		var values = modal.Data.Components.ToDictionary(c => c.CustomId, c => c.Value?.Trim() ?? "");
		var question = values.GetValueOrDefault("question", "");
		var answer = values.GetValueOrDefault("answer", "");
		if (question.Length == 0 || answer.Length == 0)
		{
			await modal.RespondAsync("A note needs a question and an answer.", ephemeral: true);
			return;
		}

		var id = memory.AddNote(thread.Id, question, answer, modal.User.Username);
		logger.LogInformation("{Helper} saved Helper note {Note} from post {Thread}", modal.User.Username, id, thread.Id);
		await modal.RespondAsync($"Saved as Helper note {id}. Sharpie will use it when a question matches. Retire it with `/{NotesCommand} retire:{id}` once the docs cover it.", ephemeral: true);
	}

	/// <summary>Helpers list the notes in use, or retire one.</summary>
	private async Task OnNotesCommandAsync(SocketSlashCommand command)
	{
		if (command.GuildId is not { } guildId || client.GetGuild(guildId) is not { } guild || !await IsHelperAsync(guild, command.User.Id))
		{
			await command.RespondAsync("Only Helpers can manage Sharpie's notes.", ephemeral: true);
			return;
		}

		if (command.Data.Options.FirstOrDefault(o => o.Name == "retire")?.Value is long retire)
		{
			await command.RespondAsync(memory.RetireNote(retire)
				? $"Helper note {retire} is retired. Sharpie won't use it again."
				: $"There is no Helper note {retire} in use.", ephemeral: true);
			return;
		}

		var parts = ReplyText.Split(SharpieMemory.List(memory.ActiveNotes(), $"/{NotesCommand}"));
		await command.RespondAsync(parts[0], ephemeral: true, allowedMentions: AllowedMentions.None, flags: NoLinkPreviews);
		foreach (var part in parts.Skip(1))
		{
			await command.FollowupAsync(part, ephemeral: true, allowedMentions: AllowedMentions.None, flags: NoLinkPreviews);
		}
	}

	private async Task OnForgetAsync(SocketSlashCommand command)
	{
		var count = memory.ForgetMember(command.User.Id);
		await command.RespondAsync(count == 0
			? "I don't have anything you told me about your game."
			: $"Forgotten: the {count} thing{(count == 1 ? "" : "s")} you told me about your game.", ephemeral: true);
	}

	/// <summary>Once a week, lists the notes in use where the Helpers can fold them into the docs.</summary>
	private async Task PostWeeklyNotesAsync()
	{
		if (options.NotesChannelId == 0 || memory.NotesListedAt is { } last && time.GetUtcNow() - last < TimeSpan.FromDays(7))
		{
			return;
		}

		if (await client.GetChannelAsync(options.NotesChannelId) is not IMessageChannel channel)
		{
			logger.LogWarning("Sharpie can't post the weekly notes list in channel {Channel}; check Sharpie__NotesChannelId", options.NotesChannelId);
			return;
		}

		var notes = memory.ActiveNotes();
		if (notes.Count > 0)
		{
			foreach (var part in ReplyText.Split(SharpieMemory.List(notes, $"/{NotesCommand}")))
			{
				await channel.SendMessageAsync(part, allowedMentions: AllowedMentions.None, flags: NoLinkPreviews);
			}
		}

		memory.NotesListedAt = time.GetUtcNow();
	}

	/// <summary>Looks for a new SharpMUSH release every few minutes while a release channel is set.</summary>
	private async Task WatchReleasesAsync(CancellationToken stoppingToken)
	{
		if (options.ReleaseChannelId == 0)
		{
			return;
		}

		try
		{
			using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.ReleaseCheckMinutes), time);
			do
			{
				try
				{
					await AnnounceReleasesAsync(stoppingToken);
				}
				catch (Exception e) when (e is not OperationCanceledException)
				{
					logger.LogError(e, "Announcing SharpMUSH releases failed; Sharpie tries again at the next look");
				}
			}
			while (await timer.WaitForNextTickAsync(stoppingToken));
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
		}
	}

	/// <summary>
	/// Announces each engine release published since the last one announced, oldest first, once its images are on
	/// Docker Hub: the version, the entry counts and the release link, then the release's whole changelog section,
	/// as consecutive messages in the release channel. In an announcement channel each is published to the servers
	/// that follow it, while Discord allows.
	/// </summary>
	private async Task AnnounceReleasesAsync(CancellationToken stoppingToken)
	{
		var releases = ReleaseNotes.Parse(await ReleaseFeed.GetStringAsync(ReleaseNotes.ReleasesApi, stoppingToken));
		if (memory.ReleasesAnnouncedThrough is not { } through)
		{
			// The first look only notes where the releases stand, so turning this on posts no past release.
			memory.ReleasesAnnouncedThrough = releases.Max(release => release.PublishedAt) ?? time.GetUtcNow();
			return;
		}

		foreach (var release in ReleaseNotes.ToAnnounce(releases, through))
		{
			if (!await ImagePublishedAsync(release, stoppingToken))
			{
				logger.LogInformation("SharpMUSH {Version} is released but its images are not on Docker Hub yet; announcing it once they are", release.Version);
				return;
			}

			if (await client.GetChannelAsync(options.ReleaseChannelId) is not ITextChannel channel)
			{
				logger.LogWarning("Sharpie can't post release announcements in channel {Channel}; check Sharpie__ReleaseChannelId", options.ReleaseChannelId);
				return;
			}

			var changelog = await ReleaseFeed.GetStringAsync(ReleaseNotes.ChangelogUrl(release), stoppingToken);
			var section = ReleaseNotes.Section(changelog, release.Version);
			if (section is null)
			{
				logger.LogWarning("CHANGELOG.md at {Tag} has no section for it; announcing it without notes", release.Tag);
			}

			var messages = ReleaseNotes.Messages(release, section ?? "");
			var publishing = channel is INewsChannel;
			for (var i = 0; i < messages.Count; i++)
			{
				var message = await channel.SendMessageAsync(messages[i], allowedMentions: AllowedMentions.None, flags: NoLinkPreviews);
				if (i == 0)
				{
					// Marked once the first message is up, so a failure from here on never posts the release twice.
					memory.ReleasesAnnouncedThrough = release.PublishedAt;
				}

				if (publishing)
				{
					try
					{
						await message.CrosspostAsync();
					}
					catch (Exception e) when (e is not OperationCanceledException)
					{
						// Discord publishes at most 10 messages an hour from one channel. The rest still go in the
						// channel; following servers miss them unless a moderator presses Publish.
						logger.LogWarning(e, "Publishing part {Part} of {Parts} of the SharpMUSH {Version} announcement failed; the rest are posted but not published", i + 1, messages.Count, release.Version);
						publishing = false;
					}
				}
			}

			logger.LogInformation("Announced SharpMUSH {Version} in {Parts} messages", release.Version, messages.Count);
		}
	}

	private static async Task<bool> ImagePublishedAsync(Release release, CancellationToken stoppingToken)
	{
		using var response = await ReleaseFeed.GetAsync(ReleaseNotes.ImageUrl(release), stoppingToken);
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return false;
		}

		response.EnsureSuccessStatusCode();
		return true;
	}

	private static string Cut(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)] + "…";

	private async Task OnButtonAsync(SocketMessageComponent button)
	{
		if (button.Channel is not SocketThreadChannel thread || !InHelpForum(thread))
		{
			return;
		}

		switch (button.Data.CustomId)
		{
			case SolvedButton:
				var asker = log.AskerOf(thread.Id) ?? ((IThreadChannel)thread).OwnerId;
				if (button.User.Id != asker && !await IsHelperAsync(thread.Guild, button.User.Id))
				{
					await button.RespondAsync("Only the person who asked can mark this solved.", ephemeral: true);
					return;
				}

				await button.DeferAsync();
				log.SetVerdict(button.Message.Id, "solved");
				await AddTagAsync(thread, AnsweredTagId());
				await ReactAsync(thread.Guild, button.Message, SharpieFace.Sparkle);
				await button.Message.ModifyAsync(m => m.Components = new ComponentBuilder().Build());
				break;
			case PersonButton:
				await button.RespondAsync("A Helper has been called.", ephemeral: true);
				await button.Message.ModifyAsync(m => m.Components = new ComponentBuilder().Build());
				await HandOverAsync(thread, button.Message, $"{button.User.Username} asked for a person.", null, SharpieFace.Confused);
				break;
		}
	}

	private async Task OnReactionAsync(Cacheable<IUserMessage, ulong> cached, Cacheable<IMessageChannel, ulong> channel, SocketReaction reaction)
	{
		if (reaction.Emote.Name != ThumbsDown || reaction.UserId == client.CurrentUser.Id
			|| await channel.GetOrDownloadAsync() is not SocketThreadChannel thread || !InHelpForum(thread))
		{
			return;
		}

		var message = await cached.GetOrDownloadAsync();
		if (message?.Author.Id != client.CurrentUser.Id || message.Components.Count == 0)
		{
			return;
		}

		log.SetVerdict(message.Id, "wrong");
		await message.ModifyAsync(m => m.Components = new ComponentBuilder().Build());
		await HandOverAsync(thread, message, "someone marked Sharpie's answer as wrong.", "Sorry about that! I've asked a Helper to check.", SharpieFace.Sad);
	}

	private ulong? AnsweredTagId() => TagId(options.AnsweredTag);

	private ulong? NeedsPersonTagId() => TagId(options.NeedsPersonTag);

	private ulong? TagId(string name) =>
		HelpForum?.Tags.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Id is { } id and not 0 ? id : null;

	private async Task AddTagAsync(SocketThreadChannel thread, ulong? tag)
	{
		if (tag is not { } id || thread.AppliedTags.Contains(id) || thread.AppliedTags.Count >= 5)
		{
			return;
		}

		try
		{
			await thread.ModifyAsync(p => p.AppliedTags = thread.AppliedTags.Append(id).ToList());
		}
		catch (Discord.Net.HttpException e)
		{
			logger.LogWarning(e, "Could not tag post {Thread}; Sharpie needs Manage Threads in the help forum", thread.Id);
		}
	}

	private static IEmote Face(SocketGuild guild, SharpieFace face) =>
		face.EmojiNames().Select(name => guild.Emotes.FirstOrDefault(e => e.Name == name)).FirstOrDefault(e => e is not null) is { } custom
			? custom
			: new Emoji(face.Fallback());

	/// <summary>The server's sticker for this mood, if stickers are on and the server has one.</summary>
	private ISticker[]? Sticker(SocketGuild guild, SharpieFace face) =>
		options.Stickers && guild.Stickers.FirstOrDefault(s => face.IsSticker(s.Name)) is { } sticker ? [sticker] : null;

	/// <summary>Adds a mood reaction. A help call made with <c>/help</c> has no message to react to.</summary>
	private static Task ReactAsync(SocketGuild guild, IMessage? message, SharpieFace face) =>
		message is null ? Task.CompletedTask : Try(() => message.AddReactionAsync(Face(guild, face)));

	private Task UnreactAsync(SocketGuild guild, IMessage? message, SharpieFace face) =>
		message is null ? Task.CompletedTask : Try(() => message.RemoveReactionAsync(Face(guild, face), client.CurrentUser.Id));

	private async Task ClearWorkingAsync(SocketGuild guild, IMessage? message)
	{
		foreach (var face in SharpieFaces.Working)
		{
			await UnreactAsync(guild, message, face);
		}
	}

	/// <summary>A reaction is decoration: a missing permission or a deleted message must not stop an answer.</summary>
	private static async Task Try(Func<Task> action)
	{
		try
		{
			await action();
		}
		catch (Discord.Net.HttpException)
		{
		}
	}

	private static string Quote(string text) => string.Join('\n', text.Trim().Split('\n').Select(line => "> " + line));
}
