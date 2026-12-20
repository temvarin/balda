using Balda.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;

namespace Balda.Client.Services;

public sealed class GameHubService(NavigationManager navigation) : IAsyncDisposable
{
    private HubConnection? _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public event Action<GameSnapshotDto>? GameUpdated;
    public event Action<string>? GameDeleted;
    public event Action? ProfilesUpdated;
    public event Action<ChatMessageDto>? ChatMessageReceived;
    public event Action<bool>? ConnectionChanged;

    public async Task EnsureConnectedAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is null)
            {
                var hubUrl = navigation.ToAbsoluteUri(BaldaConstants.GameHubPath);
                _connection = new HubConnectionBuilder()
                    .WithUrl(hubUrl)
                    .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)])
                    .Build();

                _connection.On<GameSnapshotDto>("OnGameUpdated", snapshot => GameUpdated?.Invoke(snapshot));
                _connection.On<string>("OnGameDeleted", gameId => GameDeleted?.Invoke(gameId));
                _connection.On("OnProfilesUpdated", () => ProfilesUpdated?.Invoke());
                _connection.On<ChatMessageDto>("OnChatMessageReceived", message => ChatMessageReceived?.Invoke(message));
                _connection.Reconnecting += _ =>
                {
                    ConnectionChanged?.Invoke(false);
                    return Task.CompletedTask;
                };
                _connection.Reconnected += _ =>
                {
                    ConnectionChanged?.Invoke(true);
                    return Task.CompletedTask;
                };
                _connection.Closed += _ =>
                {
                    ConnectionChanged?.Invoke(false);
                    return Task.CompletedTask;
                };
            }

            if (_connection.State == HubConnectionState.Disconnected)
            {
                await _connection.StartAsync(ct);
                ConnectionChanged?.Invoke(true);
            }
        }
        catch (HttpRequestException)
        {
            ConnectionChanged?.Invoke(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        _gate.Dispose();
    }
}
