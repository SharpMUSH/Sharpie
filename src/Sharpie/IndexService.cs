using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sharpie.Core.Answering;
using Sharpie.Core.Corpus;
using Sharpie.Core.Search;

namespace Sharpie;

/// <summary>
/// Keeps a shallow checkout of each public docs repository and rebuilds the search index from them at start
/// and on a timer.
/// </summary>
public sealed class IndexService(IOptions<SharpieOptions> options, TimeProvider time, ILogger<IndexService> logger) : BackgroundService
{
	private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public DocsIndex Index { get; } = new(Path.Combine(options.Value.DataPath, "index.db"));

	/// <summary>Completes once an index exists, whether built now or kept from an earlier run.</summary>
	public Task Ready => ready.Task;

	private string? map;

	/// <summary>
	/// The softcode guide and the docs map for the request prefix, read once per index build so they stay
	/// byte-for-byte the same.
	/// </summary>
	public string Map() => map ??= SharpiePrompt.Reference(Index.Map(), Index.ReadPage(SharpiePrompt.SoftcodeGuideUrl, int.MaxValue));

	protected override async Task ExecuteAsync(CancellationToken stopping)
	{
		Directory.CreateDirectory(options.Value.DataPath);
		if (Index.Exists)
		{
			ready.TrySetResult();
		}

		// Until a first index exists Sharpie cannot answer at all, so a failed first build is retried soon,
		// waiting twice as long each time up to half an hour, instead of at the next scheduled refresh.
		var retry = TimeSpan.FromMinutes(1);
		while (!await TryRefreshAsync(stopping) && !Index.Exists)
		{
			await Task.Delay(retry, time, stopping);
			retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromMinutes(30).Ticks));
		}

		using var timer = new PeriodicTimer(TimeSpan.FromHours(options.Value.IndexRefreshHours), time);
		while (await timer.WaitForNextTickAsync(stopping))
		{
			await TryRefreshAsync(stopping);
		}
	}

	private async Task<bool> TryRefreshAsync(CancellationToken stopping)
	{
		try
		{
			await RefreshAsync(stopping);
			ready.TrySetResult();
			return true;
		}
		catch (Exception e) when (e is not OperationCanceledException)
		{
			logger.LogError(e, "Refreshing the docs index failed; keeping the previous index");
			return false;
		}
	}

	private async Task RefreshAsync(CancellationToken stopping)
	{
		var sources = Path.Combine(options.Value.DataPath, "sources");
		var pages = new List<DocPage>();
		foreach (var source in CorpusSource.Public)
		{
			var checkout = Path.Combine(sources, source.Name);
			if (Directory.Exists(Path.Combine(checkout, ".git")))
			{
				await GitAsync(checkout, stopping, "fetch", "--depth", "1", "origin", source.Branch);
				await SparseCheckoutAsync(source, checkout, stopping);
				await GitAsync(checkout, stopping, "reset", "--hard", "FETCH_HEAD");
			}
			else if (source.SparsePaths is null)
			{
				Directory.CreateDirectory(sources);
				await GitAsync(sources, stopping, "clone", "--depth", "1", "--branch", source.Branch, source.Repository, source.Name);
			}
			else
			{
				// A blobless clone with nothing checked out fetches only the files the sparse paths name.
				Directory.CreateDirectory(sources);
				await GitAsync(sources, stopping, "clone", "--depth", "1", "--filter=blob:none", "--no-checkout",
					"--branch", source.Branch, source.Repository, source.Name);
				await SparseCheckoutAsync(source, checkout, stopping);
				await GitAsync(checkout, stopping, "checkout", source.Branch);
			}

			pages.AddRange(CorpusReader.Read(source, checkout));
		}

		DocsIndex.Build(Index.Path, pages);
		map = null;
		logger.LogInformation("Indexed {Pages} pages of the public docs", pages.Count);
	}

	private static async Task SparseCheckoutAsync(CorpusSource source, string checkout, CancellationToken stopping)
	{
		if (source.SparsePaths is { } paths)
		{
			await GitAsync(checkout, stopping, ["sparse-checkout", "set", "--no-cone", .. paths]);
		}
	}

	private static async Task GitAsync(string directory, CancellationToken stopping, params string[] arguments)
	{
		var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardError = true, RedirectStandardOutput = true };
		foreach (var argument in arguments)
		{
			start.ArgumentList.Add(argument);
		}

		using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
		var error = process.StandardError.ReadToEndAsync(stopping);
		await process.StandardOutput.ReadToEndAsync(stopping);
		await process.WaitForExitAsync(stopping);
		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {await error}");
		}
	}
}
