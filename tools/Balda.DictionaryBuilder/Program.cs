using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Balda.Infrastructure.Dictionary;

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
        if (args.Length >= 3 && string.Equals(args[0], "extract-mn-candidates", StringComparison.OrdinalIgnoreCase))
        {
            return await RunExtractMnCandidatesAsync(args[1], args[2]);
        }

        if (args.Length >= 3 && string.Equals(args[0], "compile-dsl", StringComparison.OrdinalIgnoreCase))
        {
            return await RunCompileDslAsync(args);
        }

        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage:");
            Console.Error.WriteLine("  Balda.DictionaryBuilder <input-russian_nouns.txt> <output-dir>");
            Console.Error.WriteLine("  Balda.DictionaryBuilder extract-mn-candidates <input.dsl.dz> <output.txt>");
            Console.Error.WriteLine("  Balda.DictionaryBuilder compile-dsl <input.dsl.dz> <output.blx> [--pltm-file <pltm.txt>] [--words-out <words.txt>]");
            return 2;
        }

        return await RunHarrixBuildAsync(args[0], args[1]);
    }

    private static async Task<int> RunExtractMnCandidatesAsync(string inputDslPath, string outputPath)
    {
        if (!File.Exists(inputDslPath))
        {
            Console.Error.WriteLine($"DSL file not found: {inputDslPath}");
            return 1;
        }

        var candidates = DslLexiconCompiler.ExtractMnOnlyCandidates(inputDslPath);
        await WriteUtf8LinesAsync(outputPath, candidates);
        Console.WriteLine($"Extracted {candidates.Count:N0} lowercase мн.-only noun candidates to {outputPath}");
        return 0;
    }

    private static async Task<int> RunCompileDslAsync(string[] args)
    {
        var inputDslPath = Path.GetFullPath(args[1]);
        var outputBlxPath = Path.GetFullPath(args[2]);
        string? pltmFile = null;
        string? wordsOut = null;

        for (var i = 3; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--pltm-file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                pltmFile = Path.GetFullPath(args[++i]);
            }
            else if (string.Equals(args[i], "--words-out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                wordsOut = Path.GetFullPath(args[++i]);
            }
        }

        if (!File.Exists(inputDslPath))
        {
            Console.Error.WriteLine($"DSL file not found: {inputDslPath}");
            return 1;
        }

        var pltmSet = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(pltmFile))
        {
            if (!File.Exists(pltmFile))
            {
                Console.Error.WriteLine($"Pltm allowlist file not found: {pltmFile}");
                return 1;
            }

            foreach (var line in await File.ReadAllLinesAsync(pltmFile, Encoding.UTF8))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0)
                {
                    pltmSet.Add(trimmed);
                }
            }
        }

        var sw = Stopwatch.StartNew();
        var (definitions, stats) = DslLexiconCompiler.Compile(inputDslPath, pltmSet);
        DslLexiconCompiler.WriteCompiled(outputBlxPath, definitions);
        sw.Stop();

        if (!string.IsNullOrEmpty(wordsOut))
        {
            await WriteUtf8LinesAsync(wordsOut, definitions.Select(d => d.NormalizedWord).ToArray());
        }

        var blxBytes = await File.ReadAllBytesAsync(outputBlxPath);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(blxBytes));

        Console.WriteLine($"Compiled Efremova lexicon in {sw.Elapsed.TotalSeconds:F2}s:");
        Console.WriteLine($"  Total DSL entries:       {stats.TotalEntries:N0}");
        Console.WriteLine($"  Kept nouns (total):      {stats.KeptWords:N0}");
        Console.WriteLine($"    Singular nouns:        {stats.SingularNouns:N0}");
        Console.WriteLine($"    Pluralia tantum (Pltm):{stats.PluraliaTantumNouns:N0}");
        Console.WriteLine($"  Merged Ё/Е keys:         {stats.MergedHomonymKeys:N0}");
        Console.WriteLine($"  Skipped capitalized:     {stats.SkippedCapitalized:N0}");
        Console.WriteLine($"  Skipped non-Cyr/affix:   {stats.SkippedNonRussianOrAffix:N0}");
        Console.WriteLine($"  Skipped non-noun:        {stats.SkippedNonNoun:N0}");
        Console.WriteLine($"  Skipped redirect-only:   {stats.SkippedRedirectOnly:N0}");
        Console.WriteLine($"  Skipped мн. not Pltm:    {stats.SkippedMnNotInPltm:N0}");
        Console.WriteLine($"  Output size:             {blxBytes.Length / 1024.0 / 1024.0:F2} MB ({blxBytes.Length:N0} bytes)");
        Console.WriteLine($"  SHA-256:                 {sha256}");

        // Round-trip verification & lookup benchmark
        using var reader = BinaryLexiconReader.Open(outputBlxPath);
        if (reader.WordCount != definitions.Count)
        {
            Console.Error.WriteLine($"Round-trip mismatch: expected {definitions.Count}, got {reader.WordCount}");
            return 1;
        }

        var lookupSw = Stopwatch.StartNew();
        var probes = new[] { "КОФЕ", "БАЛДА", "ДОМ", "НОЖНИЦЫ", "ВОРОТА", "ДЕНЬГИ", "ЕВРО", "ДЕПО", "КИНО", "УЧЕНЫЙ" };
        foreach (var probe in probes)
        {
            var def = await reader.GetDefinitionAsync(probe);
            Console.WriteLine($"  Probe {probe,-10} => {(def is null ? "MISSING" : $"{def.DisplayHeadword} ({def.Homonyms.Count} hom, {def.Homonyms.Sum(h => h.Senses.Count)} senses) [{def.Homonyms[0].GrammarLabel}]")}");
        }
        lookupSw.Stop();
        Console.WriteLine($"  Avg cold lookup ({probes.Length} words): {lookupSw.Elapsed.TotalMilliseconds / probes.Length:F2} ms");

        var missingSeeds5 = SeedCatalog.Seeds5.Where(s => !reader.Contains(s)).ToArray();
        var missingSeeds7 = SeedCatalog.Seeds7.Where(s => !reader.Contains(s)).ToArray();
        Console.WriteLine($"  Seeds5 coverage: {SeedCatalog.Seeds5.Length - missingSeeds5.Length}/{SeedCatalog.Seeds5.Length}" +
            (missingSeeds5.Length > 0 ? $" (missing: {string.Join(", ", missingSeeds5)})" : ""));
        Console.WriteLine($"  Seeds7 coverage: {SeedCatalog.Seeds7.Length - missingSeeds7.Length}/{SeedCatalog.Seeds7.Length}" +
            (missingSeeds7.Length > 0 ? $" (missing: {string.Join(", ", missingSeeds7)})" : ""));

        return 0;
    }

    private static async Task<int> RunHarrixBuildAsync(string rawInputPath, string rawOutputDir)
    {
        var inputPath = Path.GetFullPath(rawInputPath);
        var outputDir = Path.GetFullPath(rawOutputDir);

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
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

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
