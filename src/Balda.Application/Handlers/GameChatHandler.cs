using Balda.Domain.Model;
using Balda.Domain.Ports;
using Microsoft.Extensions.Logging;

namespace Balda.Application.Handlers;

public sealed class GameChatHandler(
    IGameRepository gameRepository,
    IGameChatRepository chatRepository,
    IUserDirectory userDirectory,
    IGameNotifier gameNotifier,
    TimeProvider timeProvider,
    ILogger<GameChatHandler> logger)
{
    public async Task<AppResult<IReadOnlyList<ChatMessage>>> GetMessagesAsync(
        GameId gameId,
        PlayerId actorId,
        CancellationToken cancellationToken = default)
    {
        var actor = userDirectory.TryGetPlayer(actorId);
        if (actor is null)
        {
            return AppResult<IReadOnlyList<ChatMessage>>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        var stored = await gameRepository.GetAsync(gameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<IReadOnlyList<ChatMessage>>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        if (stored.Value.FindSlot(actorId) is null)
        {
            return AppResult<IReadOnlyList<ChatMessage>>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        var messages = await chatRepository.GetMessagesAsync(gameId, cancellationToken);
        return AppResult<IReadOnlyList<ChatMessage>>.Success(messages);
    }

    public async Task<AppResult<ChatMessage>> SendMessageAsync(
        GameId gameId,
        PlayerId actorId,
        Guid messageId,
        string? rawText,
        CancellationToken cancellationToken = default)
    {
        var stored = await gameRepository.GetAsync(gameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<ChatMessage>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        var game = stored.Value;
        var slot = game.FindSlot(actorId);
        if (slot is null)
        {
            return AppResult<ChatMessage>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        if (!ChatRules.TryNormalizeText(rawText, out var normalizedText))
        {
            return AppResult<ChatMessage>.Failure(AppError.FromDomain(DomainError.InvalidChatMessage()));
        }

        var effectiveId = messageId == Guid.Empty ? Guid.NewGuid() : messageId;
        var message = new ChatMessage(
            effectiveId,
            game.Id,
            slot.Value,
            normalizedText,
            timeProvider.GetUtcNow());

        var saved = await chatRepository.AppendAsync(message, cancellationToken);
        AppLogs.ChatMessageSent(logger, game.Id.Value, (int)slot.Value, saved.Text.Length);

        // Broadcast via SignalR only (in-app only; no Web Push notification for chat).
        await gameNotifier.NotifyChatMessageAsync(game.Id, game.Player1.Id, game.Player2.Id, saved, cancellationToken);
        return AppResult<ChatMessage>.Success(saved);
    }
}
