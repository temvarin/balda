using Balda.Domain.Model;
using Balda.Domain.Ports;
using Balda.Domain.Rules;

namespace Balda.Application.Handlers;

public sealed record WordDefinitionLookupResult(
    string NormalizedWord,
    WordDefinition? Definition,
    bool IsInHouseDictionary);

public sealed class WordDefinitionHandler(
    IWordDefinitionProvider definitionProvider,
    IHouseDictionaryStore houseDictionary)
{
    public async Task<AppResult<WordDefinitionLookupResult>> LookupAsync(
        string? rawWord,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawWord) || !RussianAlphabet.TryNormalizeWord(rawWord, out var normalized))
        {
            return AppResult<WordDefinitionLookupResult>.Failure(AppError.FromDomain(DomainError.InvalidWord()));
        }

        var definition = await definitionProvider.GetDefinitionAsync(normalized, cancellationToken);
        var inHouse = await houseDictionary.ContainsAsync(normalized, cancellationToken);

        return AppResult<WordDefinitionLookupResult>.Success(
            new WordDefinitionLookupResult(normalized, definition, inHouse));
    }
}
