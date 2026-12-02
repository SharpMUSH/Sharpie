using Anthropic;
using Microsoft.Extensions.Options;
using Sharpie;
using Sharpie.Core.Answering;
using Sharpie.Core.Limits;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<SharpieOptions>(builder.Configuration.GetSection("Sharpie"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IndexService>();
builder.Services.AddHostedService(services => services.GetRequiredService<IndexService>());
builder.Services.AddSingleton(services => new DocsTools(services.GetRequiredService<IndexService>().Index));
builder.Services.AddSingleton(_ => new AnthropicClient { ApiKey = Secrets.Required("ANTHROPIC_API_KEY") });
builder.Services.AddSingleton(services =>
{
	var options = services.GetRequiredService<IOptions<SharpieOptions>>().Value;
	return new Answerer(
		services.GetRequiredService<AnthropicClient>(),
		services.GetRequiredService<DocsTools>(),
		new AnswererOptions { Model = options.Model, Effort = options.Effort },
		services.GetRequiredService<TimeProvider>());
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
	return new MemberLimiter(new MemberLimits(options.QuestionsPerHour, options.QuestionsPerDay), services.GetRequiredService<TimeProvider>());
});
builder.Services.AddHostedService<SharpieBot>();

await builder.Build().RunAsync();
