using System.Security.Claims;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Identity.Web;

namespace Balda.Server.Auth;

public static class BaldaAuthConstants
{
    public const string AllowedPlayersPolicy = "AllowedPlayersOnly";
    public const string DevCookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string EntraObjectIdClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";
    public const string ShortObjectIdClaim = "oid";
    public static readonly TimeSpan AuthCookieLifetime = TimeSpan.FromDays(30);
}

public sealed class AllowedPlayersRequirement : IAuthorizationRequirement;

public sealed class AllowedPlayersHandler(IUserDirectory userDirectory)
    : AuthorizationHandler<AllowedPlayersRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AllowedPlayersRequirement requirement)
    {
        var playerId = ClaimsPrincipalExtensions.TryGetPlayerId(context.User);
        if (playerId is not null && userDirectory.TryGetPlayer(playerId.Value) is not null)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public static class ClaimsPrincipalExtensions
{
    public static PlayerId? TryGetPlayerId(this ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var oid = principal.FindFirstValue(BaldaAuthConstants.EntraObjectIdClaim)
            ?? principal.FindFirstValue(BaldaAuthConstants.ShortObjectIdClaim);

        return string.IsNullOrWhiteSpace(oid) ? null : new PlayerId(oid.Trim());
    }
}

public static class AuthExtensions
{
    public static bool IsDevelopmentAuth(this IConfiguration configuration) =>
        string.Equals(configuration["Balda:AuthMode"], "Development", StringComparison.OrdinalIgnoreCase);

    public static IServiceCollection AddBaldaAuth(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var useDevAuth = configuration.IsDevelopmentAuth();

        if (useDevAuth && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Balda:AuthMode='Development' is strictly forbidden outside ASPNETCORE_ENVIRONMENT=Development.");
        }

        services.AddSingleton<IAuthorizationHandler, AllowedPlayersHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(BaldaAuthConstants.AllowedPlayersPolicy, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new AllowedPlayersRequirement());
            });

        if (useDevAuth)
        {
            services.AddAuthentication(BaldaAuthConstants.DevCookieScheme)
                .AddCookie(options =>
                {
                    options.Cookie.Name = "__balda_dev_auth";
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SameSite = SameSiteMode.Lax;
                    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    options.SlidingExpiration = true;
                    options.ExpireTimeSpan = BaldaAuthConstants.AuthCookieLifetime;
                    options.Events = new CookieAuthenticationEvents
                    {
                        OnRedirectToLogin = ctx =>
                        {
                            if (ctx.Request.Path.StartsWithSegments("/api")
                                || ctx.Request.Path.StartsWithSegments("/hubs"))
                            {
                                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                return Task.CompletedTask;
                            }

                            ctx.Response.Redirect(ctx.RedirectUri);
                            return Task.CompletedTask;
                        },
                        OnRedirectToAccessDenied = ctx =>
                        {
                            if (ctx.Request.Path.StartsWithSegments("/api")
                                || ctx.Request.Path.StartsWithSegments("/hubs"))
                            {
                                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                                return Task.CompletedTask;
                            }

                            ctx.Response.Redirect("/auth/denied");
                            return Task.CompletedTask;
                        },
                    };
                });

            return services;
        }

        services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
            .AddMicrosoftIdentityWebApp(
                configuration.GetSection("AzureAd"),
                cookieScheme: CookieAuthenticationDefaults.AuthenticationScheme,
                openIdConnectScheme: OpenIdConnectDefaults.AuthenticationScheme);

        services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
        {
            options.UseTokenLifetime = false;

            var previousRedirect = options.Events.OnRedirectToIdentityProvider;
            options.Events.OnRedirectToIdentityProvider = async ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api")
                    || ctx.Request.Path.StartsWithSegments("/hubs"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    ctx.HandleResponse();
                    return;
                }

                if (previousRedirect is not null)
                {
                    await previousRedirect(ctx);
                }
            };

            var previousTicketReceived = options.Events.OnTicketReceived;
            options.Events.OnTicketReceived = async ctx =>
            {
                if (ctx.Properties is not null)
                {
                    ctx.Properties.IsPersistent = true;
                }

                if (previousTicketReceived is not null)
                {
                    await previousTicketReceived(ctx);
                }
            };
        });

        services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
        {
            options.Cookie.Name = "__balda_auth";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.SlidingExpiration = true;
            options.ExpireTimeSpan = BaldaAuthConstants.AuthCookieLifetime;
            options.AccessDeniedPath = "/auth/denied";
            options.Events.OnRedirectToLogin = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api")
                    || ctx.Request.Path.StartsWithSegments("/hubs"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                }

                ctx.Response.Redirect(ctx.RedirectUri);
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api")
                    || ctx.Request.Path.StartsWithSegments("/hubs"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                ctx.Response.Redirect("/auth/denied");
                return Task.CompletedTask;
            };
        });

        return services;
    }
}
