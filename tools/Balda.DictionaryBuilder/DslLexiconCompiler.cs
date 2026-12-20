using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Balda.Domain.Model;
using Balda.Domain.Rules;
using Balda.Infrastructure.Dictionary;

namespace Balda.DictionaryBuilder;

public sealed record DslCompileStats(
    int TotalEntries,
    int KeptWords,
    int SingularNouns,
    int PluraliaTantumNouns,
    int MergedHomonymKeys,
    int SkippedNonRussianOrAffix,
    int SkippedCapitalized,
    int SkippedNonNoun,
    int SkippedRedirectOnly,
    int SkippedMnNotInPltm);

public static partial class DslLexiconCompiler
{
    public const string EfremovaSourceName = "Толковый словарь Ефремовой";
    private const int MaxSensesPerHomonym = 6;
    private const int MinWordLength = 2;
    private const int MaxWordLength = 25;

    private static readonly HashSet<string> NonNounTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "прил.", "нареч.", "несов.", "сов.", "неперех.", "перех.", "перех. и неперех.",
        "предик.", "межд.", "предлог", "союз", "част.", "мест.", "числ.",
        "суффикс", "префикс", "приставка", "вводн. сл.", "предикатив", "союзн. сл.",
        "сравн. ст.", "прич.", "дееприч.", "гл.", "сокращ.", "аббрев.",
    };

    private static readonly HashSet<string> SingularGenderTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "м.", "ж.", "ср.", "м. и ж.", "ж. и м.", "ср. и м.", "м. и ср.", "общ.",
    };

    private static readonly HashSet<string> StyleTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "разг.", "разг.-сниж.", "устар.", "перен.", "местн.", "нар.-поэт.",
        "книжн.", "высок.", "прост.", "ирон.", "шутл.", "пренебр.", "неодобр.",
        "груб.", "ласк.", "уменьш.", "увелич.", "спец.", "проф.", "офиц.", "жарг.",
    };

    private static readonly HashSet<string> KnownGrammarTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "нескл.", "м.", "ж.", "ср.", "м. и ж.", "ж. и м.", "мн.", "собир.", "ед.", "неизм.",
        "ср. и м.", "м. и ср.", "общ.",
    };

    [GeneratedRegex(@"\{\['\]\}(.)\{\[/'\]\}", RegexOptions.CultureInvariant)]
    private static partial Regex HeadwordStressRegex();

    [GeneratedRegex(@"\{\[/?'\]\}", RegexOptions.CultureInvariant)]
    private static partial Regex StrayHeadwordStressRegex();

    [GeneratedRegex(@"\['\](.)\[/'\]", RegexOptions.CultureInvariant)]
    private static partial Regex BodyStressRegex();

    [GeneratedRegex(@"\[p\](.*?)\[/p\]", RegexOptions.CultureInvariant)]
    private static partial Regex PTagRegex();

    [GeneratedRegex(@"\[trn\](.*?)\[/trn\]", RegexOptions.CultureInvariant)]
    private static partial Regex TrnTagRegex();

    [GeneratedRegex(@"\[ref\](.*?)\[/ref\]", RegexOptions.CultureInvariant)]
    private static partial Regex RefTagRegex();

    [GeneratedRegex(@"^\[b\]([IVXLCDM]+)\[/b\](.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex HomonymHeaderRegex();

    [GeneratedRegex(@"^\[b\]\d+\.\[/b\](.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex SenseNumberHeaderRegex();

    [GeneratedRegex(@"\[/?[a-zA-Z0-9*]+\]", RegexOptions.CultureInvariant)]
    private static partial Regex AnyDslTagRegex();

    [GeneratedRegex(@"^[а-яё]+$", RegexOptions.CultureInvariant)]
    private static partial Regex LowercaseRussianWordRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\[com\](.*?)\[/com\]", RegexOptions.CultureInvariant)]
    private static partial Regex ComTagRegex();

    public static IReadOnlyList<string> ExtractMnOnlyCandidates(string dslPath)
    {
        var candidates = new SortedSet<string>(StringComparer.Ordinal);
        EnumerateEntries(dslPath, (headwords, bodyLines) =>
        {
            var hasSg = false;
            var hasMn = false;
            foreach (var section in SplitHomonyms(bodyLines))
            {
                var pos = ClassifyHomonym(section.HeaderTags);
                if (pos == HomonymKind.SingularNoun)
                {
                    hasSg = true;
                }
                else if (pos == HomonymKind.PluralOnlyNoun)
                {
                    hasMn = true;
                }
            }

            if (hasSg || !hasMn)
            {
                return;
            }

            foreach (var rawHead in headwords)
            {
                if (TryParseHeadword(rawHead, out var plain, out _, out var normalized, out _)
                    && normalized.Length is >= MinWordLength and <= MaxWordLength)
                {
                    candidates.Add(plain);
                }
            }
        });

        return candidates.ToArray();
    }

    public static (IReadOnlyList<WordDefinition> Definitions, DslCompileStats Stats) Compile(
        string dslPath,
        IReadOnlySet<string> pluraliaTantumAllowlist)
    {
        var byKey = new Dictionary<string, WordDefinition>(65_000, StringComparer.Ordinal);
        var pltmKeysUsed = new HashSet<string>(StringComparer.Ordinal);
        // Raw article bodies indexed by lowercase plain headword for resolving noun-only `см.` redirects (e.g. налог -> налоги).
        var rawArticles = new Dictionary<string, List<HomonymSection>>(140_000, StringComparer.Ordinal);
        var pendingRedirects = new List<(string DisplayHeadword, string NormalizedKey, string? Numeral, string GrammarLabel, string TargetWord)>();

        var totalEntries = 0;
        var mergedKeys = 0;
        var skippedNonRussianOrAffix = 0;
        var skippedCapitalized = 0;
        var skippedNonNoun = 0;
        var skippedRedirectOnly = 0;
        var skippedMnNotInPltm = 0;

        EnumerateEntries(dslPath, (headwords, bodyLines) =>
        {
            totalEntries++;

            var validHeads = new List<(string Plain, string DisplayHeadword, string NormalizedKey)>(headwords.Count);
            foreach (var rawHead in headwords)
            {
                if (!TryParseHeadword(rawHead, out var plain, out var display, out var normalized, out var skipReason))
                {
                    if (skipReason == HeadSkipReason.Capitalized)
                    {
                        skippedCapitalized++;
                    }
                    else
                    {
                        skippedNonRussianOrAffix++;
                    }

                    continue;
                }

                validHeads.Add((plain, display, normalized));
            }

            if (validHeads.Count == 0)
            {
                return;
            }

            var sections = SplitHomonyms(bodyLines);
            foreach (var (plain, _, _) in validHeads)
            {
                rawArticles.TryAdd(plain, sections);
            }

            var articleHasNonNounHomonym = sections.Any(s => ClassifyHomonym(s.HeaderTags) == HomonymKind.NonNoun);
            var hadAnyNounHeader = false;
            var hadMnHeader = false;
            var hadRedirectOnlyHomonym = false;

            foreach (var (_, displayHeadword, normalized) in validHeads)
            {
                var allowPluralOnly = pluraliaTantumAllowlist.Contains(normalized);
                var acceptedHomonyms = new List<WordHomonym>();

                foreach (var section in sections)
                {
                    var kind = ClassifyHomonym(section.HeaderTags);
                    if (kind == HomonymKind.NonNoun)
                    {
                        continue;
                    }

                    if (kind == HomonymKind.PluralOnlyNoun)
                    {
                        hadMnHeader = true;
                        if (!allowPluralOnly)
                        {
                            continue;
                        }
                    }

                    hadAnyNounHeader = true;
                    var grammarLabel = BuildGrammarLabel(section.HeaderTags);
                    var senses = ExtractSenses(section);
                    if (senses.Count == 0 || AreAllBareRedirects(senses))
                    {
                        hadRedirectOnlyHomonym = true;
                        // Queue pure noun redirects (not homographs with adj/verb, e.g. exclude красный I м. см. красные I).
                        if (!articleHasNonNounHomonym && kind == HomonymKind.SingularNoun)
                        {
                            var target = TryExtractRedirectTarget(section);
                            if (!string.IsNullOrEmpty(target))
                            {
                                pendingRedirects.Add((displayHeadword, normalized, section.Numeral, grammarLabel, target));
                            }
                        }

                        continue;
                    }

                    var trimmedSenses = senses.Count > MaxSensesPerHomonym
                        ? senses.Take(MaxSensesPerHomonym).ToArray()
                        : senses.ToArray();

                    acceptedHomonyms.Add(new WordHomonym(
                        section.Numeral,
                        grammarLabel,
                        trimmedSenses));

                    if (kind == HomonymKind.PluralOnlyNoun)
                    {
                        pltmKeysUsed.Add(normalized);
                    }
                }

                if (acceptedHomonyms.Count == 0)
                {
                    if (hadRedirectOnlyHomonym)
                    {
                        skippedRedirectOnly++;
                    }
                    else if (hadMnHeader && !hadAnyNounHeader)
                    {
                        skippedMnNotInPltm++;
                    }
                    else
                    {
                        skippedNonNoun++;
                    }

                    continue;
                }

                if (byKey.TryGetValue(normalized, out var existing))
                {
                    mergedKeys++;
                    var combined = existing.Homonyms.Concat(acceptedHomonyms).ToArray();
                    byKey[normalized] = existing with { Homonyms = combined };
                }
                else
                {
                    byKey[normalized] = new WordDefinition(
                        normalized,
                        displayHeadword,
                        EfremovaSourceName,
                        acceptedHomonyms);
                }
            }
        });

        // Pass 2: Resolve pure noun redirects (e.g. налог -> налоги, рельс -> рельсы, ягода -> ягоды).
        var resolvedRedirects = 0;
        foreach (var (displayHeadword, normalized, numeral, grammarLabel, targetWord) in pendingRedirects)
        {
            if (!rawArticles.TryGetValue(targetWord, out var targetSections))
            {
                continue;
            }

            var resolvedSenses = new List<WordSense>();
            foreach (var targetSection in targetSections)
            {
                var targetKind = ClassifyHomonym(targetSection.HeaderTags);
                if (targetKind == HomonymKind.NonNoun)
                {
                    continue;
                }

                var targetSenses = ExtractSenses(targetSection);
                if (targetSenses.Count == 0 || AreAllBareRedirects(targetSenses))
                {
                    continue;
                }

                foreach (var sense in targetSenses)
                {
                    if (resolvedSenses.Count < MaxSensesPerHomonym)
                    {
                        resolvedSenses.Add(sense);
                    }
                }
            }

            if (resolvedSenses.Count == 0)
            {
                continue;
            }

            resolvedRedirects++;
            skippedRedirectOnly = Math.Max(0, skippedRedirectOnly - 1);
            var homonym = new WordHomonym(numeral, grammarLabel, resolvedSenses.ToArray());
            if (byKey.TryGetValue(normalized, out var existing))
            {
                var combined = existing.Homonyms.Concat([homonym]).ToArray();
                byKey[normalized] = existing with { Homonyms = combined };
            }
            else
            {
                byKey[normalized] = new WordDefinition(
                    normalized,
                    displayHeadword,
                    EfremovaSourceName,
                    [homonym]);
            }
        }

        _ = resolvedRedirects;

        var sorted = byKey.Values
            .OrderBy(d => d.NormalizedWord, StringComparer.Ordinal)
            .ToArray();

        var pltmCount = pltmKeysUsed.Count;
        var singularCount = sorted.Length - pltmCount;

        var stats = new DslCompileStats(
            TotalEntries: totalEntries,
            KeptWords: sorted.Length,
            SingularNouns: singularCount,
            PluraliaTantumNouns: pltmCount,
            MergedHomonymKeys: mergedKeys,
            SkippedNonRussianOrAffix: skippedNonRussianOrAffix,
            SkippedCapitalized: skippedCapitalized,
            SkippedNonNoun: skippedNonNoun,
            SkippedRedirectOnly: skippedRedirectOnly,
            SkippedMnNotInPltm: skippedMnNotInPltm);

        return (sorted, stats);
    }

    public static void WriteCompiled(string outputPath, IReadOnlyList<WordDefinition> definitions) =>
        BinaryLexiconWriter.Write(outputPath, EfremovaSourceName, definitions);

    public static IReadOnlyList<WordDefinition> CompileDslLinesForTest(
        IEnumerable<string> lines,
        IReadOnlySet<string>? pluraliaTantumAllowlist = null)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"balda-dsl-test-{Guid.NewGuid():N}.dsl");
        try
        {
            File.WriteAllLines(tempFile, lines, new UTF8Encoding(false));
            var (defs, _) = Compile(tempFile, pluraliaTantumAllowlist ?? new HashSet<string>(StringComparer.Ordinal));
            return defs;
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private enum HeadSkipReason
    {
        None,
        Capitalized,
        InvalidCharactersOrLength,
    }

    private enum HomonymKind
    {
        NonNoun,
        SingularNoun,
        PluralOnlyNoun,
    }

    private sealed class HomonymSection(string? numeral)
    {
        public string? Numeral { get; } = numeral;
        public List<string> HeaderTags { get; } = [];
        public List<string> BodyLines { get; } = [];
    }

    private static void EnumerateEntries(string dslPath, Action<List<string>, List<string>> onEntry)
    {
        using var fs = File.OpenRead(dslPath);
        Stream readStream = fs;
        GZipStream? gzip = null;
        if (dslPath.EndsWith(".dz", StringComparison.OrdinalIgnoreCase)
            || dslPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            gzip = new GZipStream(fs, CompressionMode.Decompress);
            readStream = gzip;
        }

        try
        {
            using var reader = new StreamReader(readStream, detectEncodingFromByteOrderMarks: true);
            var headwords = new List<string>();
            var bodyLines = new List<string>();
            var inBody = false;

            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                if (line[0] is not ('\t' or ' '))
                {
                    if (inBody)
                    {
                        if (headwords.Count > 0)
                        {
                            onEntry(headwords, bodyLines);
                        }

                        headwords.Clear();
                        bodyLines.Clear();
                        inBody = false;
                    }

                    headwords.Add(line.Trim());
                    continue;
                }

                inBody = true;
                var trimmed = line.Trim();
                if (trimmed.Length > 0)
                {
                    bodyLines.Add(trimmed);
                }
            }

            if (headwords.Count > 0)
            {
                onEntry(headwords, bodyLines);
            }
        }
        finally
        {
            gzip?.Dispose();
        }
    }

    private static bool TryParseHeadword(
        string rawHead,
        out string plain,
        out string displayWithStress,
        out string normalizedKey,
        out HeadSkipReason skipReason)
    {
        var stressed = HeadwordStressRegex().Replace(rawHead.Trim(), "$1\u0301");
        stressed = StrayHeadwordStressRegex().Replace(stressed, string.Empty);

        var cleanedPlain = HeadwordStressRegex().Replace(rawHead.Trim(), "$1");
        cleanedPlain = StrayHeadwordStressRegex().Replace(cleanedPlain, string.Empty);
        cleanedPlain = cleanedPlain.Trim();

        if (cleanedPlain.Length is < MinWordLength or > MaxWordLength)
        {
            plain = string.Empty;
            displayWithStress = string.Empty;
            normalizedKey = string.Empty;
            skipReason = HeadSkipReason.InvalidCharactersOrLength;
            return false;
        }

        if (char.IsUpper(cleanedPlain[0]))
        {
            plain = string.Empty;
            displayWithStress = string.Empty;
            normalizedKey = string.Empty;
            skipReason = HeadSkipReason.Capitalized;
            return false;
        }

        if (!LowercaseRussianWordRegex().IsMatch(cleanedPlain))
        {
            plain = string.Empty;
            displayWithStress = string.Empty;
            normalizedKey = string.Empty;
            skipReason = HeadSkipReason.InvalidCharactersOrLength;
            return false;
        }

        if (!RussianAlphabet.TryNormalizeWord(cleanedPlain, out var canonical))
        {
            plain = string.Empty;
            displayWithStress = string.Empty;
            normalizedKey = string.Empty;
            skipReason = HeadSkipReason.InvalidCharactersOrLength;
            return false;
        }

        plain = cleanedPlain;
        displayWithStress = stressed.Trim();
        normalizedKey = canonical;
        skipReason = HeadSkipReason.None;
        return true;
    }

    private static List<HomonymSection> SplitHomonyms(List<string> bodyLines)
    {
        var sections = new List<HomonymSection>();
        HomonymSection? current = null;

        foreach (var line in bodyLines)
        {
            var match = HomonymHeaderRegex().Match(line);
            if (match.Success)
            {
                current = new HomonymSection(match.Groups[1].Value);
                sections.Add(current);

                var remainder = match.Groups[2].Value.Trim();
                if (remainder.Length > 0)
                {
                    AddTagsFromLine(remainder, current.HeaderTags);
                }

                continue;
            }

            if (current is null)
            {
                current = new HomonymSection(numeral: null);
                sections.Add(current);
            }

            if (current.BodyLines.Count == 0
                && !line.Contains("[trn]", StringComparison.Ordinal)
                && !SenseNumberHeaderRegex().IsMatch(line)
                && line.Contains("[p]", StringComparison.Ordinal))
            {
                // Keep collecting POS tags across pronunciation-variant lines (e.g. баржа -> [p]разг.[/p] then [p]ж.[/p]).
                AddTagsFromLine(line, current.HeaderTags);
                continue;
            }

            current.BodyLines.Add(line);
        }

        return sections;
    }

    private static void AddTagsFromLine(string line, List<string> target)
    {
        foreach (Match match in PTagRegex().Matches(line))
        {
            var raw = AnyDslTagRegex().Replace(match.Groups[1].Value, string.Empty).Trim();
            if (raw.Length > 0)
            {
                target.Add(raw);
            }
        }
    }

    private static HomonymKind ClassifyHomonym(List<string> headerTags)
    {
        var hasSg = false;
        var hasMn = false;

        foreach (var tag in headerTags)
        {
            if (NonNounTags.Contains(tag))
            {
                return HomonymKind.NonNoun;
            }

            if (SingularGenderTags.Contains(tag))
            {
                hasSg = true;
            }
            else if (string.Equals(tag, "мн.", StringComparison.OrdinalIgnoreCase))
            {
                hasMn = true;
            }
        }

        if (hasSg)
        {
            return HomonymKind.SingularNoun;
        }

        if (hasMn)
        {
            return HomonymKind.PluralOnlyNoun;
        }

        return HomonymKind.NonNoun;
    }

    private static string BuildGrammarLabel(List<string> headerTags)
    {
        var grammar = new List<string>();
        foreach (var tag in headerTags)
        {
            if (KnownGrammarTags.Contains(tag) && !grammar.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                grammar.Add(tag);
            }
        }

        return grammar.Count > 0 ? string.Join(' ', grammar) : "сущ.";
    }

    private static List<WordSense> ExtractSenses(HomonymSection section)
    {
        var senses = new List<WordSense>();
        string? pendingStyle = null;

        foreach (var rawLine in section.BodyLines)
        {
            // Skip antonym/synonym bullet metadata lines.
            if (rawLine.Contains("[*]", StringComparison.Ordinal))
            {
                continue;
            }

            var senseMatch = SenseNumberHeaderRegex().Match(rawLine);
            if (senseMatch.Success)
            {
                var styles = ExtractStyleTags(senseMatch.Groups[1].Value);
                pendingStyle = styles.Count > 0 ? string.Join(" ", styles) : null;
                continue;
            }

            if (!rawLine.Contains("[trn]", StringComparison.Ordinal))
            {
                continue;
            }

            // Skip sub-shades once we already have plenty of main senses, unless there are none yet.
            var isSubShade = rawLine.Contains("[p][trn]отт.[/p]", StringComparison.Ordinal)
                || rawLine.Contains("[trn]отт.[/trn]", StringComparison.Ordinal)
                || rawLine.Contains("[p][trn]отт.", StringComparison.Ordinal);

            if (isSubShade && senses.Count >= 3)
            {
                continue;
            }

            var lineStyles = ExtractStyleTags(rawLine);
            var effectiveStyle = lineStyles.Count > 0 ? string.Join(" ", lineStyles) : pendingStyle;
            pendingStyle = null;

            var cleaned = CleanDefinitionText(rawLine);
            if (cleaned.Length == 0)
            {
                continue;
            }

            // Skip pure header-only echo like "м." or "нескл. ср."
            if (KnownGrammarTags.Contains(cleaned) || StyleTags.Contains(cleaned))
            {
                continue;
            }

            senses.Add(new WordSense(cleaned, effectiveStyle));
        }

        return senses;
    }

    private static List<string> ExtractStyleTags(string line)
    {
        var styles = new List<string>();
        foreach (Match match in PTagRegex().Matches(line))
        {
            var tag = AnyDslTagRegex().Replace(match.Groups[1].Value, string.Empty).Trim();
            if (StyleTags.Contains(tag) && !styles.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                styles.Add(tag);
            }
        }

        return styles;
    }

    private static string CleanDefinitionText(string rawLine)
    {
        // Prefer full [trn]...[/trn] content; handle Lingvo's inverted [p][trn]отт.[/p] ... [/trn] gracefully.
        var text = rawLine;
        var trnMatch = TrnTagRegex().Match(rawLine);
        if (trnMatch.Success)
        {
            text = trnMatch.Groups[1].Value;
        }
        else
        {
            // Fallback for slightly malformed tags like [p][trn]ласк. к сущ.[/p] [ref]кофе[/ref][/trn]
            text = text.Replace("[p][trn]", string.Empty, StringComparison.Ordinal)
                .Replace("[/trn][/m]", string.Empty, StringComparison.Ordinal);
        }

        // Convert inline [p]tag[/p] tags that remain inside the sense text carefully.
        text = PTagRegex().Replace(text, m =>
        {
            var inner = AnyDslTagRegex().Replace(m.Groups[1].Value, string.Empty).Trim();
            if (string.Equals(inner, "отт.", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return inner + " ";
        });

        // Clean [com](...)[/com] parenthetical hints and [ref]...[/ref] cross-references.
        text = ComTagRegex().Replace(text, "$1");
        text = RefTagRegex().Replace(text, "$1");

        // Convert stress marks inside definitions: [']а[/'] -> а\u0301
        text = BodyStressRegex().Replace(text, "$1\u0301");
        text = HeadwordStressRegex().Replace(text, "$1\u0301");
        text = StrayHeadwordStressRegex().Replace(text, string.Empty);

        // Strip remaining DSL tags and unescape bracket escapes.
        text = AnyDslTagRegex().Replace(text, string.Empty);
        text = text.Replace(@"\[", "[", StringComparison.Ordinal)
            .Replace(@"\]", "]", StringComparison.Ordinal)
            .Replace(@"\(", "(", StringComparison.Ordinal)
            .Replace(@"\)", ")", StringComparison.Ordinal);

        text = WhitespaceRegex().Replace(text, " ").Trim();
        return text;
    }

    private static bool AreAllBareRedirects(IReadOnlyList<WordSense> senses) =>
        senses.All(s =>
            s.Text.StartsWith("см.", StringComparison.OrdinalIgnoreCase)
            || s.Text.StartsWith("см ", StringComparison.OrdinalIgnoreCase)
            || s.Text.StartsWith("см. тж.", StringComparison.OrdinalIgnoreCase));

    private static string? TryExtractRedirectTarget(HomonymSection section)
    {
        foreach (var line in section.BodyLines)
        {
            if (!line.Contains("см.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var refMatch = RefTagRegex().Match(line);
            if (!refMatch.Success)
            {
                continue;
            }

            var target = AnyDslTagRegex().Replace(refMatch.Groups[1].Value, string.Empty).Trim().ToLowerInvariant();
            if (LowercaseRussianWordRegex().IsMatch(target))
            {
                return target;
            }
        }

        return null;
    }
}
