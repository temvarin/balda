using System.Security.Claims;
using Balda.Application;
using Balda.Application.Handlers;
using Balda.Contracts;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Balda.Server.Auth;
using Balda.Server.Mapping;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Balda.Server.Endpoints;

public static class BaldaEndpoints
{
    public static IEndpointRouteBuilder MapBaldaEndpoints(
        this IEndpointRouteBuilder app,
        IConfiguration configuration)
    {
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }))
            .AllowAnonymous();

        MapAuthEndpoints(app, configuration);

        var api = app.MapGroup("/api")
            .RequireAuthorization(BaldaAuthConstants.AllowedPlayersPolicy)
            .AddEndpointFilter(RequireCsrfHeaderOnMutationsAsync);

        api.MapGet("/me", async (
            ClaimsPrincipal user,
            IUserDirectory users,
            PlayerProfileHandler profiles,
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId();
            var player = playerId is not null ? users.TryGetPlayer(playerId.Value) : null;
            if (player is null)
            {
                return Results.Forbid();
            }

            var customizations = await profiles.GetCustomizationsAsync(ct);
            var opponent = users.GetOpponent(player.Slot);
            return Results.Ok(BuildCurrentUserDto(player, opponent, customizations, cfg.IsDevelopmentAuth()));
        });

        api.MapPut("/profile/display-name", async (
            UpdateDisplayNameRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            PlayerProfileHandler profiles,
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId()!.Value;
            var result = await profiles.UpdateDisplayNameAsync(playerId, request.DisplayName, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, viewerSlot: null);
            }

            var updated = result.Value!;
            var customizations = await profiles.GetCustomizationsAsync(ct);
            var opponent = users.GetOpponent(updated.Slot);
            return Results.Ok(BuildCurrentUserDto(updated, opponent, customizations, cfg.IsDevelopmentAuth()));
        });

        api.MapPut("/profile/color", async (
            UpdatePlayerColorRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            PlayerProfileHandler profiles,
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId()!.Value;
            var result = await profiles.UpdateColorAsync(playerId, request.ColorKey, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, viewerSlot: null);
            }

            var (player, _) = result.Value;
            var customizations = await profiles.GetCustomizationsAsync(ct);
            var opponent = users.GetOpponent(player.Slot);
            return Results.Ok(BuildCurrentUserDto(player, opponent, customizations, cfg.IsDevelopmentAuth()));
        });

        api.MapGet("/lobby", async (
            ClaimsPrincipal user,
            GetLobbyHandler handler,
            PlayerProfileHandler profiles,
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId()!.Value;
            var result = await handler.HandleAsync(playerId, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, viewerSlot: null);
            }

            var customizations = await profiles.GetCustomizationsAsync(ct);
            var view = result.Value!;
            var dto = new LobbyDto(
                BuildCurrentUserDto(view.CurrentPlayer, view.Opponent, customizations, cfg.IsDevelopmentAuth()),
                view.ActiveGames.Select(s => ContractMapper.ToSummaryDto(s, view.CurrentPlayer.Slot, customizations)).ToArray(),
                view.CompletedGames.Select(s => ContractMapper.ToSummaryDto(s, view.CurrentPlayer.Slot, customizations)).ToArray(),
                view.BuiltInDictionaryCount,
                view.HouseDictionaryCount);

            return Results.Ok(dto);
        });

        api.MapPost("/games", async (
            CreateGameRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            CreateGameHandler handler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await handler.HandleAsync(playerId, request.BoardSize, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, player.Slot);
            }

            var customizations = await profiles.GetCustomizationsAsync(ct);
            var snapshot = ContractMapper.ToSnapshotDto(result.Value!, player.Slot, customizations);
            return Results.Created($"/api/games/{snapshot.GameId}", snapshot);
        });

        api.MapGet("/games/{gameId}", async (
            string gameId,
            ClaimsPrincipal user,
            IUserDirectory users,
            GetGameHandler handler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await handler.HandleAsync(parsedId, playerId, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, player.Slot);
            }

            var customizations = await profiles.GetCustomizationsAsync(ct);
            return Results.Ok(ContractMapper.ToSnapshotDto(result.Value!, player.Slot, customizations));
        });

        api.MapDelete("/games/{gameId}", async (
            string gameId,
            ClaimsPrincipal user,
            IUserDirectory users,
            DeleteGameHandler handler,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await handler.HandleAsync(parsedId, playerId, ct);
            return result.IsSuccess
                ? Results.NoContent()
                : ToErrorResult(result.Error!, player.Slot);
        });

        api.MapPost("/games/{gameId}/moves", async (
            string gameId,
            SubmitMoveRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            SubmitMoveHandler handler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var input = new SubmitMoveInput(
                parsedId,
                playerId,
                request.CommandId,
                request.ExpectedVersion,
                new CellCoord(request.Placement.Row, request.Placement.Col),
                request.Letter,
                request.Path.Select(c => new CellCoord(c.Row, c.Col)).ToArray(),
                request.AllowProposal);

            var result = await handler.HandleAsync(input, ct);
            var customizations = await profiles.GetCustomizationsAsync(ct);
            return result.IsSuccess
                ? Results.Ok(ContractMapper.ToSnapshotDto(result.Value!, player.Slot, customizations))
                : ToErrorResult(result.Error!, player.Slot, customizations);
        });

        api.MapPost("/games/{gameId}/proposal/resolve", async (
            string gameId,
            ResolveProposalRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            ResolveProposalHandler handler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var input = new ResolveProposalInput(
                parsedId,
                playerId,
                request.CommandId,
                request.ExpectedVersion,
                request.Approve,
                request.AddToHouseDictionary);

            var result = await handler.HandleAsync(input, ct);
            var customizations = await profiles.GetCustomizationsAsync(ct);
            return result.IsSuccess
                ? Results.Ok(ContractMapper.ToSnapshotDto(result.Value!, player.Slot, customizations))
                : ToErrorResult(result.Error!, player.Slot, customizations);
        });

        api.MapPost("/games/{gameId}/pass", async (
            string gameId,
            PassTurnRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            PassTurnHandler handler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await handler.HandleAsync(
                new GameActionInput(parsedId, playerId, request.CommandId, request.ExpectedVersion),
                ct);
            var customizations = await profiles.GetCustomizationsAsync(ct);
            return result.IsSuccess
                ? Results.Ok(ContractMapper.ToSnapshotDto(result.Value!, player.Slot, customizations))
                : ToErrorResult(result.Error!, player.Slot, customizations);
        });

        api.MapPost("/games/{gameId}/resign", async (
            string gameId,
            ResignGameRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            ResignGameHandler handler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await handler.HandleAsync(
                new GameActionInput(parsedId, playerId, request.CommandId, request.ExpectedVersion),
                ct);
            var customizations = await profiles.GetCustomizationsAsync(ct);
            return result.IsSuccess
                ? Results.Ok(ContractMapper.ToSnapshotDto(result.Value!, player.Slot, customizations))
                : ToErrorResult(result.Error!, player.Slot, customizations);
        });

        api.MapGet("/dictionary/custom", async (HouseDictionaryHandler handler, CancellationToken ct) =>
        {
            var words = await handler.ListAsync(ct);
            return Results.Ok(new HouseDictionaryDto(words));
        });

        api.MapDelete("/dictionary/custom/{word}", async (
            string word,
            HouseDictionaryHandler handler,
            CancellationToken ct) =>
        {
            var result = await handler.RemoveAsync(word, ct);
            return result.IsSuccess
                ? Results.Ok(new HouseDictionaryDto(result.Value!))
                : ToErrorResult(result.Error!, viewerSlot: null);
        });

        api.MapGet("/dictionary/define/{word}", async (
            string word,
            WordDefinitionHandler handler,
            CancellationToken ct) =>
        {
            var result = await handler.LookupAsync(word, ct);
            return result.IsSuccess
                ? Results.Ok(ContractMapper.ToWordDefinitionLookupDto(result.Value!))
                : ToErrorResult(result.Error!, viewerSlot: null);
        });

        api.MapGet("/games/{gameId}/chat", async (
            string gameId,
            ClaimsPrincipal user,
            IUserDirectory users,
            GameChatHandler chatHandler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await chatHandler.GetMessagesAsync(parsedId, playerId, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, player.Slot);
            }

            var customizations = await profiles.GetCustomizationsAsync(ct);
            var dtos = result.Value!
                .Select(m => ContractMapper.ToChatMessageDto(m, users, customizations))
                .ToArray();
            return Results.Ok(new GameChatDto(parsedId.Value, dtos));
        });

        api.MapPost("/games/{gameId}/chat", async (
            string gameId,
            SendChatMessageRequest request,
            ClaimsPrincipal user,
            IUserDirectory users,
            GameChatHandler chatHandler,
            PlayerProfileHandler profiles,
            CancellationToken ct) =>
        {
            if (!GameId.TryParse(gameId, out var parsedId))
            {
                return Results.BadRequest(new ApiErrorDto("invalid_game_id", "Некорректный идентификатор партии."));
            }

            var playerId = user.TryGetPlayerId()!.Value;
            var player = users.TryGetPlayer(playerId)!;
            var result = await chatHandler.SendMessageAsync(parsedId, playerId, request.MessageId, request.Text, ct);
            if (!result.IsSuccess)
            {
                return ToErrorResult(result.Error!, player.Slot);
            }

            var customizations = await profiles.GetCustomizationsAsync(ct);
            return Results.Ok(ContractMapper.ToChatMessageDto(result.Value!, users, customizations));
        });

        api.MapGet("/push/public-key", (PushSubscriptionHandler handler) =>
        {
            var key = handler.GetPublicKey();
            return Results.Ok(new PushPublicKeyDto(!string.IsNullOrWhiteSpace(key), key));
        });

        api.MapPost("/push/subscriptions", async (
            PushSubscriptionRequest request,
            ClaimsPrincipal user,
            PushSubscriptionHandler handler,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId()!.Value;
            var result = await handler.SubscribeAsync(
                playerId,
                request.Endpoint,
                request.P256dh,
                request.Auth,
                ct);

            return result.IsSuccess
                ? Results.NoContent()
                : ToErrorResult(result.Error!, viewerSlot: null);
        });

        api.MapDelete("/push/subscriptions", async (
            [AsParameters] UnsubscribeQuery query,
            ClaimsPrincipal user,
            PushSubscriptionHandler handler,
            CancellationToken ct) =>
        {
            var playerId = user.TryGetPlayerId()!.Value;
            await handler.UnsubscribeAsync(playerId, query.Endpoint, ct);
            return Results.NoContent();
        });

        return app;
    }

    private sealed record UnsubscribeQuery(string Endpoint);

    private static void MapAuthEndpoints(IEndpointRouteBuilder app, IConfiguration configuration)
    {
        var isDevAuth = configuration.IsDevelopmentAuth();

        app.MapGet("/auth/info", async (IUserDirectory users, PlayerProfileHandler profiles, CancellationToken ct) =>
        {
            var customizations = isDevAuth ? await profiles.GetCustomizationsAsync(ct) : null;
            return Results.Ok(new
            {
                mode = isDevAuth ? "Development" : "EntraId",
                players = isDevAuth
                    ? users.GetAllPlayers().Select(p => new
                    {
                        slot = (int)p.Slot,
                        displayName = ContractMapper.ResolveName(p, customizations),
                    }).ToArray()
                    : [],
            });
        }).AllowAnonymous();

        app.MapGet("/auth/login", (HttpContext ctx, string? returnUrl) =>
        {
            var target = SanitizeReturnUrl(returnUrl);
            if (isDevAuth)
            {
                return Results.Redirect(target);
            }

            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = target, IsPersistent = true },
                [OpenIdConnectDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        app.MapPost("/auth/logout", async (HttpContext ctx) =>
        {
            if (isDevAuth)
            {
                await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Ok();
            }

            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok();
        }).AllowAnonymous();

        app.MapGet("/auth/signout", async (HttpContext ctx) =>
        {
            if (isDevAuth)
            {
                await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Redirect("/");
            }

            return Results.SignOut(
                new AuthenticationProperties { RedirectUri = "/" },
                [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        if (isDevAuth)
        {
            app.MapGet("/auth/dev-login/{slot:int}", async (
                int slot,
                string? returnUrl,
                HttpContext ctx,
                IUserDirectory users) =>
            {
                if (slot is not (1 or 2))
                {
                    return Results.BadRequest("Некорректный слот игрока.");
                }

                var player = users.GetPlayerBySlot((PlayerSlot)slot);
                var claims = new[]
                {
                    new Claim(BaldaAuthConstants.EntraObjectIdClaim, player.Id.Value),
                    new Claim(ClaimTypes.Name, player.DisplayName),
                };
                var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
                var principal = new ClaimsPrincipal(identity);
                await ctx.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    principal,
                    new AuthenticationProperties { IsPersistent = true });

                return Results.Redirect(SanitizeReturnUrl(returnUrl));
            }).AllowAnonymous();
        }

        app.MapGet("/auth/denied", () => Results.Content(
            """
            <!doctype html>
            <html lang="ru">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Балда — Доступ ограничен</title>
              <style>
                body { font-family: system-ui, -apple-system, sans-serif; background: #f7f3ec; color: #1f1d1a; display: grid; place-items: center; min-height: 100dvh; margin: 0; padding: 1.5rem; }
                main { max-width: 24rem; background: #fff; border: 1px solid #e2dacf; border-radius: 1rem; padding: 1.5rem; text-align: center; }
                a { display: inline-block; margin-top: 1rem; padding: .75rem 1.25rem; background: #1f6f6b; color: #fff; border-radius: .75rem; text-decoration: none; font-weight: 600; }
              </style>
            </head>
            <body>
              <main>
                <h1>Доступ ограничен</h1>
                <p>Эта игра доступна только двум разрешённым игрокам.</p>
                <a href="/auth/signout">Выйти и сменить аккаунт</a>
              </main>
            </body>
            </html>
            """,
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status403Forbidden))
            .AllowAnonymous();
    }

    private static async ValueTask<object?> RequireCsrfHeaderOnMutationsAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method))
        {
            if (!context.HttpContext.Request.Headers.TryGetValue(BaldaConstants.CsrfHeaderName, out var header)
                || !string.Equals(header.ToString(), BaldaConstants.CsrfHeaderValue, StringComparison.Ordinal))
            {
                return Results.BadRequest(new ApiErrorDto(
                    "csrf_header_missing",
                    "Отсутствует защитный заголовок клиента."));
            }
        }

        return await next(context);
    }

    private static CurrentUserDto BuildCurrentUserDto(
        PlayerProfile player,
        PlayerProfile opponent,
        IReadOnlyDictionary<PlayerSlot, PlayerCustomization> customizations,
        bool isDevAuth) => new(
        player.Id.Value,
        ContractMapper.ResolveName(player, customizations),
        (int)player.Slot,
        ContractMapper.ResolveColor(player.Slot, customizations),
        ContractMapper.ResolveName(opponent, customizations),
        ContractMapper.ResolveColor(opponent.Slot, customizations),
        isDevAuth);

    private static IResult ToErrorResult(
        AppError error,
        PlayerSlot? viewerSlot,
        IReadOnlyDictionary<PlayerSlot, PlayerCustomization>? customizations = null)
    {
        var latest = error.LatestGame is not null && viewerSlot.HasValue
            ? ContractMapper.ToSnapshotDto(error.LatestGame, viewerSlot.Value, customizations)
            : null;

        var payload = new ApiErrorDto(error.Code, error.Message, latest);
        return error.Kind switch
        {
            FailureKind.NotFound => Results.NotFound(payload),
            FailureKind.Forbidden => Results.Json(payload, statusCode: StatusCodes.Status403Forbidden),
            FailureKind.Conflict => Results.Conflict(payload),
            _ => Results.BadRequest(payload),
        };
    }

    private static string SanitizeReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl)
            || !returnUrl.StartsWith('/')
            || returnUrl.StartsWith("//", StringComparison.Ordinal))
        {
            return "/";
        }

        return returnUrl;
    }
}
