using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Anthropic;
using Sharpie.Core.Replies;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace Sharpie.Core.Answering;

/// <summary>Settings for how Sharpie calls Claude.</summary>
public sealed record AnswererOptions
{
	public string Model { get; init; } = "claude-opus-5-5";
	public string Effort { get; init; } = "medium";
	public int MaxRounds { get; init; } = 8;
	public int MaxTokens { get; init; } = 16_000;
	/// <summary>After this long, or a third round of tools, the asker sees Sharpie thinking hard.</summary>
	public TimeSpan ThinkingHardAfter { get; init; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Answers one question: a loop of Claude calls in which Claude may search and read the public docs, or
/// ask for a person, until it writes its reply.
/// </summary>
/// <remarks>
/// Every request starts with the same prefix: the tools, Sharpie's instructions and the docs map. The map
/// carries a one-hour cache marker, so questions within an hour of each other read that prefix at the
/// cache price instead of paying for it again; <see cref="KeepWarmAsync"/> renews it when the forum is quiet.
/// The growing tail of one question's tool calls is cached for five minutes by the top-level marker.
/// </remarks>
public sealed class Answerer(AnthropicClient client, DocsTools tools, AnswererOptions options, TimeProvider time, Func<string> docsMap)
{
	private long lastRequestTicks;

	/// <summary>When the last request to Claude started, which is when its cache entry's hour began.</summary>
	public DateTimeOffset LastRequestAt => new(Interlocked.Read(ref lastRequestTicks), TimeSpan.Zero);

	private static readonly List<BetaToolUnion> ToolDefinitions =
	[
		Tool(DocsTools.Search,
			"Search the public SharpMUSH docs: the docs site, every in-game help topic, the softcode guide and the package READMEs. Returns matching sections with their addresses.",
			("query", "Words to search for, such as a command, function or the topic of the question.")),
		Tool(DocsTools.Read,
			"Read a whole page of the public docs by the address search_docs gave.",
			("url", "The page address from a search result.")),
		Tool(DocsTools.HandOver,
			"Ask a human Helper to take this question. Use it when the docs do not answer it, or a person must handle it.",
			("reason", "One sentence for the Helpers: what is missing or why a person is needed.")),
		Tool(DocsTools.EditAnswer,
			"Replace your most recent answer in this post with a corrected one. Use it when the member asks you to correct or change something in that answer, or you find a mistake in it. Give the whole corrected answer, Sources line included.",
			("text", "The whole corrected answer, formatted as a reply, under 1,500 characters.")),
		Tool(DocsTools.RememberMember,
			"Remember one short fact the member stated about their own game or setup, such as the server version they run or that they imported a PennMUSH database, so you have it when they ask again. Only what they said about themselves; never their opinions, other people, or anything private.",
			("fact", "The fact in a few words, as you would say it back to them: \"Runs SharpMUSH 1.1.3\".")),
	];

	/// <param name="question">The post, with earlier messages of the same post, as the member wrote them.</param>
	/// <param name="progress">Told each time Sharpie moves to a new stage, for the reaction the asker sees.</param>
	/// <param name="spent">Told what each model call cost as soon as it returns, so a failure later still counts.</param>
	public async Task<Answer> AnswerAsync(string question, Func<AnswerStage, Task> progress, Action<decimal> spent, CancellationToken cancellation)
	{
		var started = time.GetTimestamp();
		var messages = new List<BetaMessageParam>
		{
			new BetaUserMessageParam { Content = question },
		};
		var cost = 0m;
		string? handOver = null;
		string? edited = null;
		var remembered = new List<string>();
		var pages = new List<string>();
		Answer Done(Answer answer) => answer with { Remembered = remembered };
		var thinkingHard = false;

		for (var round = 1; round <= options.MaxRounds; round++)
		{
			if (!thinkingHard && (round >= 3 || time.GetElapsedTime(started) >= options.ThinkingHardAfter))
			{
				thinkingHard = true;
				await progress(AnswerStage.ThinkingHard);
			}

			var response = await SendAsync(Request(messages, options.MaxTokens, cacheTail: true), cancellation);

			var callCost = Cost(options.Model, response.Usage);
			spent(callCost);
			cost += callCost;

			if (response.StopReason == "refusal")
			{
				return Done(new Answer("", handOver ?? "Claude declined to answer this question.", cost, pages));
			}

			if (response.StopReason == "max_tokens")
			{
				return Done(new Answer("", handOver ?? "Sharpie's reply ran past its length limit.", cost, pages));
			}

			var assistant = new List<BetaContentBlockParam>();
			var results = new List<BetaContentBlockParam>();
			var text = new StringBuilder();
			var lastFallback = LastFallbackIndex(response.Content);
			for (var i = 0; i < response.Content.Count; i++)
			{
				var block = response.Content[i];
				if (block.TryPickFallback(out var fallback))
				{
					// The switch point stays where it was; the declined model's thinking and calls before it
					// are not echoed back, its text is.
					assistant.Add(new BetaFallbackBlockParam { From = new BetaFallbackInfoParam { Model = fallback.From.Model }, To = new BetaFallbackInfoParam { Model = fallback.To.Model } });
				}
				else if (i < lastFallback && !block.TryPickText(out _))
				{
					continue;
				}
				else if (block.TryPickText(out var textBlock))
				{
					assistant.Add(new BetaTextBlockParam { Text = textBlock.Text });
					text.Append(textBlock.Text);
				}
				else if (block.TryPickThinking(out var thinking))
				{
					assistant.Add(new BetaThinkingBlockParam { Thinking = thinking.Thinking, Signature = thinking.Signature });
				}
				else if (block.TryPickRedactedThinking(out var redacted))
				{
					assistant.Add(new BetaRedactedThinkingBlockParam { Data = redacted.Data });
				}
				else if (block.TryPickToolUse(out var use))
				{
					assistant.Add(new BetaToolUseBlockParam { ID = use.ID, Name = use.Name, Input = use.Input });
					var outcome = tools.Run(use.Name, use.Input);
					handOver ??= outcome.HandOverReason;
					edited = outcome.EditedAnswer ?? edited;
					if (outcome.Remembered is { } fact && !remembered.Contains(fact))
					{
						remembered.Add(fact);
					}

					if (outcome.PageRead is { } page && !pages.Contains(page))
					{
						pages.Add(page);
					}

					results.Add(new BetaToolResultBlockParam { ToolUseID = use.ID, Content = outcome.Text, IsError = outcome.IsError });
				}
			}

			if (response.StopReason != "tool_use" || results.Count == 0)
			{
				var reply = ReplyText.EscapeKaomoji(text.ToString().Trim());
				if (reply.Length == 0)
				{
					return Done(edited is not null && handOver is null
						? new Answer("", null, cost, pages, edited)
						: new Answer("", handOver ?? "Sharpie wrote no reply.", cost, pages));
				}

				var found = handOver is null ? WritingCheck.Find(reply) : [];
				if (found.Count > 0)
				{
					messages.Add(new BetaAssistantMessageParam { Content = assistant });
					try
					{
						var (rewritten, rewriteCost) = await RewriteAsync(messages, found, cancellation);
						spent(rewriteCost);
						cost += rewriteCost;
						reply = rewritten ?? reply;
					}
					catch (Exception e) when (e is not OperationCanceledException)
					{
						// The rewrite is optional: a failed request keeps the finished reply.
					}
				}

				return Done(new Answer(reply, handOver, cost, pages, edited));
			}

			messages.Add(new BetaAssistantMessageParam { Content = assistant });
			messages.Add(new BetaUserMessageParam { Content = results });
		}

		return Done(new Answer("", handOver ?? "Sharpie ran out of steps before answering.", cost, pages));
	}

	/// <summary>
	/// Asks once for the reply again without the wording <see cref="WritingCheck"/> found. Null when the rewrite
	/// is empty, was cut off, or is no better, so the first reply stands.
	/// </summary>
	private async Task<(string? Reply, decimal Cost)> RewriteAsync(List<BetaMessageParam> messages, IReadOnlyList<string> found, CancellationToken cancellation)
	{
		messages.Add(new BetaUserMessageParam { Content = WritingCheck.RewriteRequest(found) });
		var response = await SendAsync(Request(messages, options.MaxTokens, cacheTail: true), cancellation);
		var cost = Cost(options.Model, response.Usage);
		if (response.StopReason == "max_tokens" || response.StopReason == "refusal" || response.StopReason == "tool_use")
		{
			return (null, cost);
		}

		var text = new StringBuilder();
		foreach (var block in response.Content)
		{
			if (block.TryPickText(out var textBlock))
			{
				text.Append(textBlock.Text);
			}
		}

		var reply = ReplyText.EscapeKaomoji(text.ToString().Trim());
		return (reply.Length == 0 || WritingCheck.Find(reply).Count >= found.Count ? null : reply, cost);
	}

	/// <summary>
	/// Renews the one-hour cache entry for the shared prefix with a request that writes nothing
	/// (<c>max_tokens</c> 0), so the next question after a quiet hour still reads it cheaply. Returns what it cost.
	/// </summary>
	public async Task<decimal> KeepWarmAsync(CancellationToken cancellation)
	{
		var response = await SendAsync(Request([new BetaUserMessageParam { Content = "warmup" }], maxTokens: 0, cacheTail: false), cancellation);
		return Cost(options.Model, response.Usage);
	}

	private Task<BetaMessage> SendAsync(MessageCreateParams request, CancellationToken cancellation)
	{
		Interlocked.Exchange(ref lastRequestTicks, time.GetUtcNow().UtcTicks);
		return client.Beta.Messages.Create(request, cancellation);
	}

	/// <summary>
	/// One request. Everything before <paramref name="messages"/> must be the same for every request, or the
	/// cache entry is missed: the tools, the instructions, the docs map, the effort and the fallback settings.
	/// </summary>
	private MessageCreateParams Request(List<BetaMessageParam> messages, long maxTokens, bool cacheTail) => new()
	{
		Model = options.Model,
		MaxTokens = maxTokens,
		Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
		Fallbacks = new Default(),
		System = new List<BetaTextBlockParam>
		{
			new() { Text = SharpiePrompt.System },
			new() { Text = docsMap(), CacheControl = new BetaCacheControlEphemeral { Ttl = Ttl.Ttl1h } },
		},
		CacheControl = cacheTail ? new BetaCacheControlEphemeral() : null,
		OutputConfig = new BetaOutputConfig { Effort = options.Effort },
		Tools = ToolDefinitions,
		Messages = messages,
	};

	private static int LastFallbackIndex(IReadOnlyList<BetaContentBlock> content)
	{
		for (var i = content.Count - 1; i >= 0; i--)
		{
			if (content[i].TryPickFallback(out _))
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>
	/// What one response cost. With a server-side fallback the top-level usage covers only the attempt that
	/// produced the message, so each attempt in <c>iterations</c> is priced at its own model's rates instead.
	/// A declined attempt is counted too: whether it is billed depends on why it was declined, and counting it
	/// keeps the spend limit on the safe side.
	/// </summary>
	public static decimal Cost(string model, BetaUsage usage)
	{
		if (usage.Iterations is not { Count: > 0 } iterations)
		{
			return Cost(ModelPrices.For(model), usage.InputTokens, usage.OutputTokens, usage.CacheCreationInputTokens, usage.CacheCreation?.Ephemeral1hInputTokens, usage.CacheReadInputTokens);
		}

		var total = 0m;
		foreach (var iteration in iterations)
		{
			if (iteration.TryPickBetaMessageIterationUsage(out var message))
			{
				total += Cost(ModelPrices.ForAttempt(message.Model, model), message.InputTokens, message.OutputTokens, message.CacheCreationInputTokens, message.CacheCreation?.Ephemeral1hInputTokens, message.CacheReadInputTokens);
			}
			else if (iteration.TryPickBetaFallbackMessageIterationUsage(out var fallback))
			{
				total += Cost(ModelPrices.ForAttempt(fallback.Model, model), fallback.InputTokens, fallback.OutputTokens, fallback.CacheCreationInputTokens, fallback.CacheCreation?.Ephemeral1hInputTokens, fallback.CacheReadInputTokens);
			}
		}

		return total;
	}

	private static decimal Cost(ModelPrices prices, long input, long output, long? written, long? written1h, long? read)
	{
		var hour = written1h ?? 0;
		return prices.Cost(input, output, (written ?? 0) - hour, hour, read ?? 0);
	}

	private static BetaTool Tool(string name, string description, (string Name, string Description) parameter) => new()
	{
		Name = name,
		Description = description,
		InputSchema = new()
		{
			Properties = new Dictionary<string, JsonElement>
			{
				[parameter.Name] = JsonSerializer.SerializeToElement(new { type = "string", description = parameter.Description }),
			},
			Required = [parameter.Name],
		},
	};
}
