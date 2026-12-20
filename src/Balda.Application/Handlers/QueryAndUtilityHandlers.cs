using Balda.Domain.Model;
using Balda.Domain.Ports;
using Balda.Domain.Rules;

namespace Balda.Application.Handlers;

public sealed class PlayerProfileHandler(
    IPlayerProfileStore profileStore,
    IUserDirectory userDirectory,
    IGameNotifier gameNotifier)
{
    public const int MaxDisplayNameLength = 24;

    public Task<IReadOnlyDictionary<PlayerSlot, PlayerCustomization>> GetCustomizationsAsync(
        CancellationToken cancellationToken = default) =>
        profileStore.GetCustomizationsAsync(cancellationToken);

    public async Task<AppResult<PlayerProfile>> UpdateDisplayNameAsync(
        PlayerId actorId,
        string? rawDisplayName,
        CancellationToken cancellationToken = default)
    {
        var player = userDirectory.TryGetPlayer(actorId);
        if (player is null)
        {
            return AppResult<PlayerProfile>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        var trimmed = rawDisplayName?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > MaxDisplayNameLength)
        {
            return AppResult<PlayerProfile>.Failure(AppError.FromDomain(DomainError.InvalidDisplayName()));
        }

        await profileStore.SetDisplayNameAsync(player.Slot, trimmed, cancellationToken);
        await gameNotifier.NotifyProfilesUpdatedAsync(
            userDirectory.GetPlayerBySlot(PlayerSlot.Player1).Id,
            userDirectory.GetPlayerBySlot(PlayerSlot.Player2).Id,
            cancellationToken);
        return AppResult<PlayerProfile>.Success(player with { DisplayName = trimmed });
    }

    public async Task<AppResult<(PlayerProfile Player, string ColorKey)>> UpdateColorAsync(
        PlayerId actorId,
        string? rawColorKey,
        CancellationToken cancellationToken = default)
    {
        var player = userDirectory.TryGetPlayer(actorId);
        if (player is null)
        {
            return AppResult<(PlayerProfile, string)>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        if (!PlayerColors.IsValid(rawColorKey))
        {
            return AppResult<(PlayerProfile, string)>.Failure(AppError.FromDomain(DomainError.InvalidPlayerColor()));
        }

        var normalized = rawColorKey!.Trim().ToLowerInvariant();
        await profileStore.SetColorKeyAsync(player.Slot, normalized, cancellationToken);
        await gameNotifier.NotifyProfilesUpdatedAsync(
            userDirectory.GetPlayerBySlot(PlayerSlot.Player1).Id,
            userDirectory.GetPlayerBySlot(PlayerSlot.Player2).Id,
            cancellationToken);
        return AppResult<(PlayerProfile, string)>.Success((player, normalized));
    }
}

public sealed class GetLobbyHandler(
    IGameRepository gameRepository,
    IWordDictionary wordDictionary,
    IHouseDictionaryStore houseDictionary,
    IPlayerProfileStore profileStore,
    IUserDirectory userDirectory)
{
    public async Task<AppResult<LobbyView>> HandleAsync(
        PlayerId viewerId,
        CancellationToken cancellationToken = default)
    {
        var viewer = userDirectory.TryGetPlayer(viewerId);
        if (viewer is null)
        {
            return AppResult<LobbyView>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        var summaries = await gameRepository.ListSummariesAsync(cancellationToken);
        var houseWords = await houseDictionary.GetWordsAsync(cancellationToken);
        var customizations = await profileStore.GetCustomizationsAsync(cancellationToken);
        var opponent = userDirectory.GetOpponent(viewer.Slot);

        if (customizations.TryGetValue(viewer.Slot, out var viewerCustom) && !string.IsNullOrWhiteSpace(viewerCustom.DisplayName))
        {
            viewer = viewer with { DisplayName = viewerCustom.DisplayName };
        }

        if (customizations.TryGetValue(opponent.Slot, out var oppCustom) && !string.IsNullOrWhiteSpace(oppCustom.DisplayName))
        {
            opponent = opponent with { DisplayName = oppCustom.DisplayName };
        }

        var active = summaries
            .Where(s => s.Status != GameStatus.Completed)
            .OrderByDescending(s => s.UpdatedAtUtc)
            .ToArray();

        var completed = summaries
            .Where(s => s.Status == GameStatus.Completed)
            .OrderByDescending(s => s.UpdatedAtUtc)
            .Take(20)
            .ToArray();

        return AppResult<LobbyView>.Success(new LobbyView(
            viewer,
            opponent,
            active,
            completed,
            wordDictionary.WordCount,
            houseWords.Count));
    }
}

public sealed class GetGameHandler(IGameRepository gameRepository)
{
    public async Task<AppResult<Game>> HandleAsync(
        GameId gameId,
        PlayerId viewerId,
        CancellationToken cancellationToken = default)
    {
        var stored = await gameRepository.GetAsync(gameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        if (stored.Value.FindSlot(viewerId) is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        return AppResult<Game>.Success(stored.Value);
    }
}

public sealed class HouseDictionaryHandler(IHouseDictionaryStore houseDictionary)
{
    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
        houseDictionary.GetWordsAsync(cancellationToken);

    public async Task<AppResult<IReadOnlyList<string>>> RemoveAsync(
        string rawWord,
        CancellationToken cancellationToken = default)
    {
        if (!RussianAlphabet.TryNormalizeWord(rawWord, out var normalized))
        {
            return AppResult<IReadOnlyList<string>>.Failure(AppError.FromDomain(DomainError.InvalidWord()));
        }

        await houseDictionary.RemoveWordAsync(normalized, cancellationToken);
        var updated = await houseDictionary.GetWordsAsync(cancellationToken);
        return AppResult<IReadOnlyList<string>>.Success(updated);
    }
}

public sealed class PushSubscriptionHandler(
    IPushSubscriptionStore subscriptionStore,
    IPushNotificationService pushNotifications,
    TimeProvider timeProvider)
{
    public string? GetPublicKey() => pushNotifications.GetVapidPublicKey();

    public async Task<AppResult<bool>> SubscribeAsync(
        PlayerId playerId,
        string endpoint,
        string p256dh,
        string auth,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(p256dh)
            || string.IsNullOrWhiteSpace(auth))
        {
            return AppResult<bool>.Failure(new AppError(
                FailureKind.Validation,
                "invalid_push_subscription",
                "Некорректные данные подписки на уведомления."));
        }

        var record = new PushSubscriptionRecord(
            endpoint.Trim(),
            p256dh.Trim(),
            auth.Trim(),
            timeProvider.GetUtcNow());

        await subscriptionStore.UpsertAsync(playerId, record, cancellationToken);
        return AppResult<bool>.Success(true);
    }

    public async Task UnsubscribeAsync(
        PlayerId playerId,
        string endpoint,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            await subscriptionStore.DeleteByEndpointAsync(playerId, endpoint.Trim(), cancellationToken);
        }
    }
}
