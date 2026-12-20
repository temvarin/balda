using System.Net;
using System.Text.Json;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Balda.Infrastructure.Push;

public sealed class VapidOptions
{
    public const string SectionName = "Push:Vapid";

    public string? Subject { get; set; }
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Subject)
        && !string.IsNullOrWhiteSpace(PublicKey)
        && !string.IsNullOrWhiteSpace(PrivateKey);
}

internal static partial class PushLogs
{
    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "Web Push VAPID keys not configured; push notifications are disabled")]
    public static partial void Disabled(ILogger logger);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Removed expired Web Push subscription for player {PlayerId} (HTTP {StatusCode})")]
    public static partial void SubscriptionPruned(ILogger logger, string playerId, int statusCode);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "Failed to send Web Push notification for game {GameId} (HTTP {StatusCode})")]
    public static partial void SendFailed(ILogger logger, Exception ex, string gameId, int statusCode);
}

public sealed class VapidPushNotificationService : IPushNotificationService
{
    private readonly IPushSubscriptionStore _subscriptionStore;
    private readonly PushServiceClient _pushClient;
    private readonly VapidOptions _options;
    private readonly ILogger<VapidPushNotificationService> _logger;

    public VapidPushNotificationService(
        IPushSubscriptionStore subscriptionStore,
        HttpClient httpClient,
        IOptions<VapidOptions> options,
        ILogger<VapidPushNotificationService> logger)
    {
        _subscriptionStore = subscriptionStore;
        _options = options.Value;
        _logger = logger;
        _pushClient = new PushServiceClient(httpClient);

        if (_options.IsConfigured)
        {
            _pushClient.DefaultAuthentication = new VapidAuthentication(
                _options.PublicKey!,
                _options.PrivateKey!)
            {
                Subject = _options.Subject!,
            };
        }
        else
        {
            PushLogs.Disabled(_logger);
        }
    }

    public string? GetVapidPublicKey() => _options.IsConfigured ? _options.PublicKey : null;

    public Task NotifyTurnAsync(
        PlayerId recipient,
        GameId gameId,
        string body,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            recipient,
            gameId,
            title: "Балда — ваш ход",
            body: body,
            cancellationToken);

    public Task NotifyProposalAsync(
        PlayerId recipient,
        GameId gameId,
        string proposerName,
        string word,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            recipient,
            gameId,
            title: "Балда — проверка слова",
            body: $"{proposerName} предлагает слово «{word}». Засчитать?",
            cancellationToken);

    private async Task SendAsync(
        PlayerId recipient,
        GameId gameId,
        string title,
        string body,
        CancellationToken cancellationToken)
    {
        if (!_options.IsConfigured)
        {
            return;
        }

        var subscriptions = await _subscriptionStore.GetForPlayerAsync(recipient, cancellationToken);
        if (subscriptions.Count == 0)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            title,
            body,
            url = $"/game/{gameId.Value}",
            gameId = gameId.Value,
        });

        var message = new PushMessage(payload)
        {
            Urgency = PushMessageUrgency.Normal,
            Topic = $"balda-{gameId.Value}",
        };

        foreach (var sub in subscriptions)
        {
            var target = new PushSubscription
            {
                Endpoint = sub.Endpoint,
                Keys = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["p256dh"] = sub.P256dh,
                    ["auth"] = sub.Auth,
                },
            };

            try
            {
                await _pushClient.RequestPushMessageDeliveryAsync(target, message, cancellationToken);
            }
            catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                await _subscriptionStore.DeleteByEndpointAsync(recipient, sub.Endpoint, cancellationToken);
                PushLogs.SubscriptionPruned(_logger, recipient.Value, (int)ex.StatusCode);
            }
            catch (PushServiceClientException ex)
            {
                PushLogs.SendFailed(_logger, ex, gameId.Value, (int)ex.StatusCode);
            }
        }
    }
}
