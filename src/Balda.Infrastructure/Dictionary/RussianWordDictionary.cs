using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Balda.Domain.Rules;

namespace Balda.Infrastructure.Dictionary;

public sealed record DictionaryManifest(
    string SourceRepository,
    string SourceCommit,
    string SourceUrl,
    string License,
    string Normalization,
    int RawLineCount,
    int SkippedLineCount,
    int WordCount,
    int Seed5Count,
    int Seed7Count,
    int NounsGzipBytes,
    string NounsGzipSha256);

public sealed class RussianWordDictionary : IWordDictionary
{
    public const string NounsResourceName = "Balda.Dictionary.ru-nouns.txt.gz";
    public const string Seeds5ResourceName = "Balda.Dictionary.ru-seeds-5.txt";
    public const string Seeds7ResourceName = "Balda.Dictionary.ru-seeds-7.txt";
    public const string ManifestResourceName = "Balda.Dictionary.dictionary-manifest.json";

    private readonly FrozenSet<string> _words;
    private readonly ImmutableArray<string> _seeds5;
    private readonly ImmutableArray<string> _seeds7;

    public RussianWordDictionary()
    {
        var assembly = typeof(RussianWordDictionary).Assembly;

        _words = LoadCompressedWords(assembly, NounsResourceName);
        _seeds5 = LoadSeedWords(assembly, Seeds5ResourceName);
        _seeds7 = LoadSeedWords(assembly, Seeds7ResourceName);
        Manifest = LoadManifest(assembly, ManifestResourceName);
    }

    public int WordCount => _words.Count;
    public DictionaryManifest Manifest { get; }
    public ImmutableArray<string> Seeds5 => _seeds5;
    public ImmutableArray<string> Seeds7 => _seeds7;

    public bool Contains(string normalizedWord) =>
        RussianAlphabet.TryNormalizeWord(normalizedWord, out var canonical)
        && _words.Contains(canonical);

    public string PickSeedWord(BoardSize size, IReadOnlySet<string> recentlyUsedSeeds)
    {
        var pool = size == BoardSize.FiveByFive ? _seeds5 : _seeds7;
        var available = pool
            .Where(seed => !recentlyUsedSeeds.Contains(seed))
            .ToArray();

        var source = available.Length > 0 ? available : pool.AsSpan().ToArray();
        var index = RandomNumberGenerator.GetInt32(source.Length);
        return source[index];
    }

    public static string ComputeEmbeddedNounsSha256()
    {
        var assembly = typeof(RussianWordDictionary).Assembly;
        using var stream = assembly.GetManifestResourceStream(NounsResourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{NounsResourceName}'.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Convert.ToHexStringLower(SHA256.HashData(memory.ToArray()));
    }

    private static FrozenSet<string> LoadCompressedWords(System.Reflection.Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{resourceName}'.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);

        var set = new HashSet<string>(55_000, StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                set.Add(line);
            }
        }

        return set.ToFrozenSet(StringComparer.Ordinal);
    }

    private static ImmutableArray<string> LoadSeedWords(System.Reflection.Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{resourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var builder = ImmutableArray.CreateBuilder<string>();
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                builder.Add(trimmed);
            }
        }

        return builder.ToImmutable();
    }

    private static DictionaryManifest LoadManifest(System.Reflection.Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{resourceName}'.");
        return JsonSerializer.Deserialize<DictionaryManifest>(stream)
            ?? throw new InvalidOperationException($"Failed to parse '{resourceName}'.");
    }
}
