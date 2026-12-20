using System.Net;
using System.Security.Cryptography;
using Azure;
using Azure.Storage.Blobs;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Balda.Infrastructure.Dictionary;

/// <summary>
/// Authoritative dictionary facade serving the private BLX1 Efremova lexicon when available
/// (Azure Blob Storage in production or local App_Data in development) and falling back cleanly
/// to the embedded MIT Harrix/Russian-Nouns word list for CI and open-source clones.
/// </summary>
public sealed partial class OverlayRussianWordDictionary(
    RussianWordDictionary fallback,
    IConfiguration configuration,
    ILogger<OverlayRussianWordDictionary> logger,
    BlobServiceClient? blobServiceClient = null) : IWordDictionary, IWordDefinitionProvider, IDisposable
{
    private const string FallbackSourceName = "Встроенный словарь";
    private const string DictionaryContainer = "dictionary";

    private BinaryLexiconReader? _overlay;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool _initialized;

    public int WordCount => _overlay?.WordCount ?? fallback.WordCount;
    public string SourceName => _overlay?.SourceName ?? FallbackSourceName;

    public bool Contains(string normalizedWord) =>
        _overlay is not null ? _overlay.Contains(normalizedWord) : fallback.Contains(normalizedWord);

    public ValueTask<WordDefinition?> GetDefinitionAsync(
        string normalizedWord,
        CancellationToken cancellationToken = default) =>
        _overlay is not null
            ? _overlay.GetDefinitionAsync(normalizedWord, cancellationToken)
            : ValueTask.FromResult<WordDefinition?>(null);

    public string PickSeedWord(BoardSize size, IReadOnlySet<string> recentlyUsedSeeds)
    {
        if (_overlay is null)
        {
            return fallback.PickSeedWord(size, recentlyUsedSeeds);
        }

        var pool = (size == BoardSize.FiveByFive ? fallback.Seeds5 : fallback.Seeds7)
            .Where(seed => _overlay.Contains(seed))
            .ToArray();

        if (pool.Length == 0)
        {
            return fallback.PickSeedWord(size, recentlyUsedSeeds);
        }

        var available = pool.Where(seed => !recentlyUsedSeeds.Contains(seed)).ToArray();
        var source = available.Length > 0 ? available : pool;
        return source[RandomNumberGenerator.GetInt32(source.Length)];
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _initGate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            var provider = configuration["Storage:Provider"] ?? "FileSystem";
            string? pathToLoad = null;

            if (string.Equals(provider, "AzureBlob", StringComparison.OrdinalIgnoreCase)
                && blobServiceClient is not null)
            {
                var blobName = configuration["Dictionary:LexiconBlobName"];
                if (!string.IsNullOrWhiteSpace(blobName))
                {
                    pathToLoad = await EnsureBlobLexiconCachedAsync(blobServiceClient, blobName.Trim(), cancellationToken);
                }
            }
            else
            {
                var configuredLocal = configuration["Dictionary:LocalLexiconPath"];
                var localRoot = configuration["Storage:LocalPath"] ?? "App_Data";
                var candidate = !string.IsNullOrWhiteSpace(configuredLocal)
                    ? Path.GetFullPath(configuredLocal)
                    : Path.Combine(Path.GetFullPath(localRoot), "lexicon.blx");

                if (File.Exists(candidate))
                {
                    pathToLoad = candidate;
                }
            }

            if (pathToLoad is not null && File.Exists(pathToLoad))
            {
                _overlay = BinaryLexiconReader.Open(pathToLoad);
                LogLexiconLoaded(logger, _overlay.SourceName, _overlay.WordCount, pathToLoad);
            }
            else
            {
                LogLexiconFallback(logger, fallback.WordCount);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLexiconLoadFailed(logger, ex, fallback.WordCount);
        }
        finally
        {
            _initGate.Release();
        }
    }

    private async Task<string?> EnsureBlobLexiconCachedAsync(
        BlobServiceClient serviceClient,
        string blobName,
        CancellationToken cancellationToken)
    {
        var container = serviceClient.GetBlobContainerClient(DictionaryContainer);
        var blob = container.GetBlobClient(blobName);
        var cachePath = Path.Combine(Path.GetTempPath(), "balda-lexicon.blx");
        var etagPath = Path.Combine(Path.GetTempPath(), "balda-lexicon.etag");

        try
        {
            var props = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
            var remoteETag = props.Value.ETag.ToString();

            if (File.Exists(cachePath) && File.Exists(etagPath))
            {
                var localETag = (await File.ReadAllTextAsync(etagPath, cancellationToken)).Trim();
                if (string.Equals(localETag, remoteETag, StringComparison.Ordinal))
                {
                    return cachePath;
                }
            }

            var tempPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
            await blob.DownloadToAsync(tempPath, cancellationToken);
            File.Move(tempPath, cachePath, overwrite: true);
            await File.WriteAllTextAsync(etagPath, remoteETag, cancellationToken);
            return cachePath;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            LogLexiconBlobMissing(logger, blobName);
            return null;
        }
    }

    public void Dispose()
    {
        _overlay?.Dispose();
        _initGate.Dispose();
    }

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "Loaded lexicon '{SourceName}' with {WordCount} words from {Path}")]
    private static partial void LogLexiconLoaded(ILogger logger, string sourceName, int wordCount, string path);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Using embedded MIT fallback dictionary ({WordCount} words); no BLX lexicon configured")]
    private static partial void LogLexiconFallback(ILogger logger, int wordCount);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "Configured lexicon blob '{BlobName}' was not found; falling back to embedded dictionary")]
    private static partial void LogLexiconBlobMissing(ILogger logger, string blobName);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Warning, Message = "Failed to load external BLX lexicon; falling back to embedded dictionary ({WordCount} words)")]
    private static partial void LogLexiconLoadFailed(ILogger logger, Exception exception, int wordCount);
}
