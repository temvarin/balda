using Balda.Contracts;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Balda.Server.Auth;
using Balda.Server.Mapping;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Balda.Server.Realtime;

[Authorize(Policy = BaldaAuthConstants.AllowedPlayersPolicy)]
public sealed class GameHub : Hub<IGameClient>
{
    public override async Task OnConnectedAsync()
    {
        var playerId = Context.User?.TryGetPlayerId();
        if (playerId is not null)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, PlayerGroup(playerId.Value));
        }

        await base.OnConnectedAsync();
    }

    public Task SubscribeGame(string gameId)
    {
        if (!GameId.TryParse(gameId, out var parsed))
        {
            return Task.CompletedTask;
        }

        return Groups.AddToGroupAsync(Context.ConnectionId, GameGroup(parsed));
    }

    public Task UnsubscribeGame(string gameId)
    {
        if (!GameId.TryParse(gameId, out var parsed))
        {
            return Task.CompletedTask;
        }

        return Groups.RemoveFromGroupAsync(Context.ConnectionId, GameGroup(parsed));
    }

    public static string PlayerGroup(PlayerId id) => $"player:{id.Value}";
    public static string GameGroup(GameId id) => $"game:{id.Value}";
}

public sealed class SignalRGameNotifier(
    IHubContext<GameHub, IGameClient> hubContext,
    IPlayerProfileStore profileStore,
    IUserDirectory userDirectory) : IGameNotifier
{
    public async Task NotifyGameUpdatedAsync(Game game, CancellationToken cancellationToken = default)
    {
        var customizations = await profileStore.GetCustomizationsAsync(cancellationToken);
        var p1Snapshot = ContractMapper.ToSnapshotDto(game, PlayerSlot.Player1, customizations);
        var p2Snapshot = ContractMapper.ToSnapshotDto(game, PlayerSlot.Player2, customizations);

        await Task.WhenAll(
            hubContext.Clients.Group(GameHub.PlayerGroup(game.Player1.Id)).OnGameUpdated(p1Snapshot),
            hubContext.Clients.Group(GameHub.PlayerGroup(game.Player2.Id)).OnGameUpdated(p2Snapshot));
    }

    public Task NotifyGameDeletedAsync(
        GameId gameId,
        PlayerId player1Id,
        PlayerId player2Id,
        CancellationToken cancellationToken = default) =>
        Task.WhenAll(
            hubContext.Clients.Group(GameHub.PlayerGroup(player1Id)).OnGameDeleted(gameId.Value),
            hubContext.Clients.Group(GameHub.PlayerGroup(player2Id)).OnGameDeleted(gameId.Value));

    public Task NotifyProfilesUpdatedAsync(
        PlayerId player1Id,
        PlayerId player2Id,
        CancellationToken cancellationToken = default) =>
        Task.WhenAll(
            hubContext.Clients.Group(GameHub.PlayerGroup(player1Id)).OnProfilesUpdated(),
            hubContext.Clients.Group(GameHub.PlayerGroup(player2Id)).OnProfilesUpdated());

    public async Task NotifyChatMessageAsync(
        GameId gameId,
        PlayerId player1Id,
        PlayerId player2Id,
        ChatMessage message,
        CancellationToken cancellationToken = default)
    {
        var customizations = await profileStore.GetCustomizationsAsync(cancellationToken);
        var dto = ContractMapper.ToChatMessageDto(message, userDirectory, customizations);
        await Task.WhenAll(
            hubContext.Clients.Group(GameHub.PlayerGroup(player1Id)).OnChatMessageReceived(dto),
            hubContext.Clients.Group(GameHub.PlayerGroup(player2Id)).OnChatMessageReceived(dto));
    }
}
