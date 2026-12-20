using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Balda.DictionaryBuilder;

internal static class Program
{
    private const string SourceRepository = "Harrix/Russian-Nouns";
    private const string SourceCommit = "6f0ae9f0619cf0401c6935b7cbba1165bf4c7f19";
    private const string SourceUrl =
        "https://raw.githubusercontent.com/Harrix/Russian-Nouns/6f0ae9f0619cf0401c6935b7cbba1165bf4c7f19/dist/russian_nouns.txt";

    private const int MinWordLength = 2;
    private const int MaxWordLength = 25;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: Balda.DictionaryBuilder <input-russian_nouns.txt> <output-dir>");
            return 2;
        }

        var inputPath = Path.GetFullPath(args[0]);
        var outputDir = Path.GetFullPath(args[1]);

        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"Input dictionary file not found: {inputPath}");
            return 1;
        }

        Directory.CreateDirectory(outputDir);

        var rawLines = await File.ReadAllLinesAsync(inputPath, Encoding.UTF8);
        var normalizedWords = new HashSet<string>(StringComparer.Ordinal);
        var skippedCount = 0;

        foreach (var rawLine in rawLines)
        {
            if (TryNormalizeWord(rawLine, out var normalized))
            {
                normalizedWords.Add(normalized);
            }
            else
            {
                skippedCount++;
            }
        }

        var sortedWords = normalizedWords
            .OrderBy(w => w, StringComparer.Ordinal)
            .ToArray();

        if (sortedWords.Length < 40_000)
        {
            Console.Error.WriteLine($"Unexpectedly small dictionary: {sortedWords.Length} words.");
            return 1;
        }

        var validatedSeeds5 = ValidateSeeds(SeedCatalog.Seeds5, 5, normalizedWords);
        var validatedSeeds7 = ValidateSeeds(SeedCatalog.Seeds7, 7, normalizedWords);

        var nounsGzipPath = Path.Combine(outputDir, "ru-nouns.txt.gz");
        await WriteGzipLinesAsync(nounsGzipPath, sortedWords);

        var seeds5Path = Path.Combine(outputDir, "ru-seeds-5.txt");
        await WriteUtf8LinesAsync(seeds5Path, validatedSeeds5);

        var seeds7Path = Path.Combine(outputDir, "ru-seeds-7.txt");
        await WriteUtf8LinesAsync(seeds7Path, validatedSeeds7);

        var gzipBytes = await File.ReadAllBytesAsync(nounsGzipPath);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(gzipBytes));

        var manifest = new DictionaryManifest(
            SourceRepository: SourceRepository,
            SourceCommit: SourceCommit,
            SourceUrl: SourceUrl,
            License: "MIT",
            Normalization: "Uppercase Russian Cyrillic (А-Я), Ё canonicalized to Е, length 2..25, deduplicated, ordinal-sorted",
            RawLineCount: rawLines.Length,
            SkippedLineCount: skippedCount,
            WordCount: sortedWords.Length,
            Seed5Count: validatedSeeds5.Length,
            Seed7Count: validatedSeeds7.Length,
            NounsGzipBytes: gzipBytes.Length,
            NounsGzipSha256: sha256);

        var manifestPath = Path.Combine(outputDir, "dictionary-manifest.json");
        var manifestJson = JsonSerializer.Serialize(manifest, JsonOptions) + "\n";
        await File.WriteAllTextAsync(manifestPath, manifestJson, new UTF8Encoding(false));

        Console.WriteLine(
            $"Built dictionary: {sortedWords.Length} nouns ({gzipBytes.Length:N0} bytes gz), " +
            $"{validatedSeeds5.Length} seeds(5), {validatedSeeds7.Length} seeds(7), " +
            $"skipped {skippedCount}. SHA-256: {sha256}");

        return 0;
    }

    private static string[] ValidateSeeds(IReadOnlyList<string> candidates, int expectedLength, HashSet<string> dictionary)
    {
        var validated = new HashSet<string>(StringComparer.Ordinal);
        var invalid = new List<string>();

        foreach (var candidate in candidates)
        {
            if (!TryNormalizeWord(candidate, out var normalized)
                || normalized.Length != expectedLength
                || !dictionary.Contains(normalized))
            {
                invalid.Add(candidate);
                continue;
            }

            validated.Add(normalized);
        }

        if (invalid.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid {expectedLength}-letter seed word(s): {string.Join(", ", invalid)}");
        }

        return validated.OrderBy(w => w, StringComparer.Ordinal).ToArray();
    }

    private static bool TryNormalizeWord(string raw, out string normalized)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length is < MinWordLength or > MaxWordLength)
        {
            normalized = string.Empty;
            return false;
        }

        var buffer = new char[trimmed.Length];
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (c is 'ё' or 'Ё')
            {
                buffer[i] = 'Е';
                continue;
            }

            if (c is >= 'а' and <= 'я')
            {
                buffer[i] = (char)(c - ('а' - 'А'));
                continue;
            }

            if (c is >= 'А' and <= 'Я')
            {
                buffer[i] = c;
                continue;
            }

            normalized = string.Empty;
            return false;
        }

        normalized = new string(buffer);
        return true;
    }

    private static async Task WriteGzipLinesAsync(string path, IReadOnlyList<string> lines)
    {
        await using var fileStream = File.Create(path);
        // Deterministic gzip header (zeroed timestamp via manual/clean stream write)
        await using var gzipStream = new GZipStream(fileStream, CompressionLevel.SmallestSize);
        await using var writer = new StreamWriter(gzipStream, new UTF8Encoding(false))
        {
            NewLine = "\n",
        };

        foreach (var line in lines)
        {
            await writer.WriteLineAsync(line);
        }
    }

    private static async Task WriteUtf8LinesAsync(string path, IReadOnlyList<string> lines)
    {
        await using var writer = new StreamWriter(path, false, new UTF8Encoding(false))
        {
            NewLine = "\n",
        };

        foreach (var line in lines)
        {
            await writer.WriteLineAsync(line);
        }
    }

    private sealed record DictionaryManifest(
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
}
