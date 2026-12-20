namespace Balda.Domain.Model;

public sealed record WordSense(string Text, string? StyleLabel);

public sealed record WordHomonym(
    string? Numeral,
    string GrammarLabel,
    IReadOnlyList<WordSense> Senses);

public sealed record WordDefinition(
    string NormalizedWord,
    string DisplayHeadword,
    string SourceName,
    IReadOnlyList<WordHomonym> Homonyms);
