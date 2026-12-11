using Anthropic;
using Microsoft.Extensions.Options;
using Sharpie;
using Sharpie.Core.Answering;
using Sharpie.Core.Limits;
using Sharpie.Core.Memory;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddOptions<SharpieOptions>()
	.Bind(builder.Configuration.GetSection("Sharpie"))
	.Validate(o => o.Concurrency >= 1, "Sharpie__Concurrency must be at least 1.")
	.Validate(o => o.QuestionsPerHour >= 1 && o.QuestionsPerDay >= 1, "Sharpie__QuestionsPerHour and Sharpie__QuestionsPerDay must be at least 1.")
	.Validate(o => o.MaxAttachmentBytes >= 1 && o.MaxQuestionCharacters >= 1, "Sharpie__MaxAttachmentBytes and Sharpie__MaxQuestionCharacters must be at least 1.")
	.Validate(o => o.IndexRefreshHours > 0, "Sharpie__IndexRefreshHours must be above 0.")
	.Validate(o => o.ReleaseCheckMinutes >= 1, "Sharpie__ReleaseCheckMinutes must be at least 1.")
	.Validate(o => ModelPrices.Known.ContainsKey(o.Model), $"Sharpie__Model must be one of: {string.Join(", ", ModelPrices.Known.Keys)}.")
	.ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IndexService>();
builder.Services.AddHostedService(services => services.GetRequiredService<IndexService>());
builder.Services.AddSingleton(services =>
{
	var options = services.GetRequiredService<IOptions<SharpieOptions>>().Value;
	Directory.CreateDirectory(options.DataPath);
	return new SharpieMemory(Path.Combine(options.DataPath, "memory.db"), services.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton(services => new DocsTools(services.GetRequiredService<IndexService>().Index, services.GetRequiredService<SharpieMemory>()));
builder.Services.AddSingleton(_ => new AnthropicClient { ApiKey = Secrets.Required("ANTHROPIC_API_KEY") });
builder.Services.AddSingleton(services =>
{
	var options = services.GetRequiredService<IOptions<SharpieOptions>>().Value;
	return new Answerer(
		services.GetRequiredService<AnthropicClient>(),
		services.GetRequiredService<DocsTools>(),
		new AnswererOptions { Model = options.Model, Effort = options.Effort },
		services.GetRequiredService<TimeProvider>(),
		services.GetRequiredService<IndexService>().Map);
});
builder.Services.AddSingleton(services =>
{
	var options = services.GetRequiredService<IOptions<SharpieOptions>>().Value;
	Directory.CreateDirectory(options.DataPath);
	return new SharpieLog(Path.Combine(options.DataPath, "sharpie.db"), services.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton(services =>
{
	var options = services.GetRequiredService<IOptions<SharpieOptions>>().Value;
	var time = services.GetRequiredService<TimeProvider>();
	var log = services.GetRequiredService<SharpieLog>();
	var boost = new QuestionBoost(options.ReferenceCostUsd, options.MaxQuestionBoost);
	return new MemberLimiter(new MemberLimits(options.QuestionsPerHour, options.QuestionsPerDay), time, () => boost.From(log, time));
});
builder.Services.AddHostedService<SharpieBot>();
builder.Services.AddHostedService<CacheKeeper>();

await builder.Build().RunAsync();
