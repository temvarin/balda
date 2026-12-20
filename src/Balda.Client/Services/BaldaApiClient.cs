using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Balda.Contracts;

namespace Balda.Client.Services;

public sealed record ApiCallResult<T>(
    bool IsSuccess,
    T? Value,
    HttpStatusCode StatusCode,
    ApiErrorDto? Error)
{
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
    public bool IsForbidden => StatusCode == HttpStatusCode.Forbidden;
}

public sealed record AuthInfoDto(string Mode, IReadOnlyList<DevPlayerOption> Players);
public sealed record DevPlayerOption(int Slot, string DisplayName);

public sealed class BaldaApiClient(HttpClient httpClient)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public async Task<AuthInfoDto?> GetAuthInfoAsync(CancellationToken ct = default)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<AuthInfoDto>("/auth/info", JsonOptions, ct);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public Task<ApiCallResult<LobbyDto>> GetLobbyAsync(CancellationToken ct = default) =>
        SendAsync<LobbyDto>(HttpMethod.Get, "/api/lobby", body: null, ct);

    public Task<ApiCallResult<CurrentUserDto>> GetMeAsync(CancellationToken ct = default) =>
        SendAsync<CurrentUserDto>(HttpMethod.Get, "/api/me", body: null, ct);

    public Task<ApiCallResult<CurrentUserDto>> UpdateDisplayNameAsync(string displayName, CancellationToken ct = default) =>
        SendAsync<CurrentUserDto>(HttpMethod.Put, "/api/profile/display-name", new UpdateDisplayNameRequest(displayName), ct);

    public Task<ApiCallResult<CurrentUserDto>> UpdateColorAsync(string colorKey, CancellationToken ct = default) =>
        SendAsync<CurrentUserDto>(HttpMethod.Put, "/api/profile/color", new UpdatePlayerColorRequest(colorKey), ct);

    public async Task<bool> DeleteGameAsync(string gameId, CancellationToken ct = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"/api/games/{Uri.EscapeDataString(gameId)}");
        message.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        using var response = await httpClient.SendAsync(message, ct);
        return response.IsSuccessStatusCode;
    }

    public Task<ApiCallResult<GameSnapshotDto>> CreateGameAsync(int boardSize, CancellationToken ct = default) =>
        SendAsync<GameSnapshotDto>(HttpMethod.Post, "/api/games", new CreateGameRequest(boardSize), ct);

    public Task<ApiCallResult<GameSnapshotDto>> GetGameAsync(string gameId, CancellationToken ct = default) =>
        SendAsync<GameSnapshotDto>(HttpMethod.Get, $"/api/games/{Uri.EscapeDataString(gameId)}", body: null, ct);

    public Task<ApiCallResult<GameSnapshotDto>> SubmitMoveAsync(
        string gameId,
        SubmitMoveRequest request,
        CancellationToken ct = default) =>
        SendAsync<GameSnapshotDto>(HttpMethod.Post, $"/api/games/{Uri.EscapeDataString(gameId)}/moves", request, ct);

    public Task<ApiCallResult<GameSnapshotDto>> ResolveProposalAsync(
        string gameId,
        ResolveProposalRequest request,
        CancellationToken ct = default) =>
        SendAsync<GameSnapshotDto>(HttpMethod.Post, $"/api/games/{Uri.EscapeDataString(gameId)}/proposal/resolve", request, ct);

    public Task<ApiCallResult<GameSnapshotDto>> PassTurnAsync(
        string gameId,
        PassTurnRequest request,
        CancellationToken ct = default) =>
        SendAsync<GameSnapshotDto>(HttpMethod.Post, $"/api/games/{Uri.EscapeDataString(gameId)}/pass", request, ct);

    public Task<ApiCallResult<GameSnapshotDto>> ResignGameAsync(
        string gameId,
        ResignGameRequest request,
        CancellationToken ct = default) =>
        SendAsync<GameSnapshotDto>(HttpMethod.Post, $"/api/games/{Uri.EscapeDataString(gameId)}/resign", request, ct);

    public Task<ApiCallResult<HouseDictionaryDto>> GetHouseDictionaryAsync(CancellationToken ct = default) =>
        SendAsync<HouseDictionaryDto>(HttpMethod.Get, "/api/dictionary/custom", body: null, ct);

    public Task<ApiCallResult<HouseDictionaryDto>> DeleteHouseWordAsync(string word, CancellationToken ct = default) =>
        SendAsync<HouseDictionaryDto>(HttpMethod.Delete, $"/api/dictionary/custom/{Uri.EscapeDataString(word)}", body: null, ct);

    public Task<ApiCallResult<WordDefinitionLookupDto>> GetWordDefinitionAsync(string word, CancellationToken ct = default) =>
        SendAsync<WordDefinitionLookupDto>(HttpMethod.Get, $"/api/dictionary/define/{Uri.EscapeDataString(word)}", body: null, ct);

    public Task<ApiCallResult<GameChatDto>> GetChatAsync(string gameId, CancellationToken ct = default) =>
        SendAsync<GameChatDto>(HttpMethod.Get, $"/api/games/{Uri.EscapeDataString(gameId)}/chat", body: null, ct);

    public Task<ApiCallResult<ChatMessageDto>> SendChatMessageAsync(
        string gameId,
        SendChatMessageRequest request,
        CancellationToken ct = default) =>
        SendAsync<ChatMessageDto>(HttpMethod.Post, $"/api/games/{Uri.EscapeDataString(gameId)}/chat", request, ct);

    public Task<ApiCallResult<PushPublicKeyDto>> GetPushPublicKeyAsync(CancellationToken ct = default) =>
        SendAsync<PushPublicKeyDto>(HttpMethod.Get, "/api/push/public-key", body: null, ct);

    public async Task<bool> SavePushSubscriptionAsync(PushSubscriptionRequest request, CancellationToken ct = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/push/subscriptions")
        {
            Content = JsonContent.Create(request, options: JsonOptions),
        };
        message.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        using var response = await httpClient.SendAsync(message, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> DeletePushSubscriptionAsync(string endpoint, CancellationToken ct = default)
    {
        var url = $"/api/push/subscriptions?endpoint={Uri.EscapeDataString(endpoint)}";
        using var message = new HttpRequestMessage(HttpMethod.Delete, url);
        message.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        using var response = await httpClient.SendAsync(message, ct);
        return response.IsSuccessStatusCode;
    }

    private async Task<ApiCallResult<T>> SendAsync<T>(
        HttpMethod method,
        string url,
        object? body,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        try
        {
            using var response = await httpClient.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
                return new ApiCallResult<T>(true, value, response.StatusCode, null);
            }

            ApiErrorDto? error = null;
            try
            {
                error = await response.Content.ReadFromJsonAsync<ApiErrorDto>(JsonOptions, ct);
            }
            catch (JsonException)
            {
                // Ignore unparseable body (e.g. HTML 401/403 from proxy).
            }

            return new ApiCallResult<T>(false, default, response.StatusCode, error);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<T>(
                false,
                default,
                HttpStatusCode.ServiceUnavailable,
                new ApiErrorDto("network_error", "Нет соединения с сервером. Попробуйте ещё раз."));
        }
    }
}
