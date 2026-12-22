using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Balda.Contracts;
using Balda.Domain.Model;
using Balda.Infrastructure.Dictionary;
using Balda.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace Balda.Server.Tests;

public sealed class DictionaryIntegrityTests
{
    [Fact]
    public void EmbeddedDictionary_MatchesManifestSha256_AndContainsCoreNouns()
    {
        var dict = new RussianWordDictionary();

        Assert.Equal(dict.Manifest.NounsGzipSha256, RussianWordDictionary.ComputeEmbeddedNounsSha256());
        Assert.True(dict.WordCount >= 40_000, $"Expected >= 40,000 nouns, got {dict.WordCount}");
        Assert.Equal(dict.Manifest.WordCount, dict.WordCount);

        Assert.True(dict.Contains("БАЛДА"));
        Assert.True(dict.Contains("КОЛБА"));
        Assert.True(dict.Contains("ЕЖ"));
        Assert.True(dict.Contains("ёж")); // Ё -> Е canonicalization
        Assert.True(dict.Contains("НОЖНИЦЫ"));
        Assert.False(dict.Contains("NONEXISTENT"));
        Assert.False(dict.Contains("ФЫВАПРГШЩ"));

        Assert.All(dict.Seeds5, seed =>
        {
            Assert.Equal(5, seed.Length);
            Assert.True(dict.Contains(seed), $"Seed5 '{seed}' missing from dictionary");
        });

        Assert.All(dict.Seeds7, seed =>
        {
            Assert.Equal(7, seed.Length);
            Assert.True(dict.Contains(seed), $"Seed7 '{seed}' missing from dictionary");
        });
    }

    [Fact]
    public async Task BinaryLexicon_RoundTripsDefinitions_WithYoAndStressPreserved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"balda-blx-test-{Guid.NewGuid():N}.blx");
        try
        {
            var entries = new[]
            {
                new WordDefinition(
                    "КОФЕ",
                    "ко\u0301фе",
                    "Толковый словарь Ефремовой",
                    [new WordHomonym(null, "нескл. м.", [new WordSense("Напиток из зёрен.", null)])]),
                new WordDefinition(
                    "ЕЖ",
                    "ёж",
                    "Толковый словарь Ефремовой",
                    [new WordHomonym(null, "м.", [new WordSense("Колючее животное.", null)])]),
            };

            BinaryLexiconWriter.Write(path, "Толковый словарь Ефремовой", entries, blockSize: 1);

            using var reader = BinaryLexiconReader.Open(path);
            Assert.Equal(2, reader.WordCount);
            Assert.Equal("Толковый словарь Ефремовой", reader.SourceName);
            Assert.True(reader.Contains("кофе"));
            Assert.True(reader.Contains("ёж"));
            Assert.False(reader.Contains("песо"));

            var coffee = await reader.GetDefinitionAsync("КОФЕ");
            Assert.NotNull(coffee);
            Assert.Equal("ко\u0301фе", coffee!.DisplayHeadword);
            Assert.Equal("нескл. м.", coffee.Homonyms[0].GrammarLabel);

            var hedgehog = await reader.GetDefinitionAsync("ёж");
            Assert.NotNull(hedgehog);
            Assert.Equal("ёж", hedgehog!.DisplayHeadword);

            Assert.Null(await reader.GetDefinitionAsync("НЕСУЩЕСТВУЕТ"));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}

public sealed class ServerIntegrationTests : IDisposable
{
    private const string Player1Oid = "11111111-1111-1111-1111-111111111111";
    private const string Player2Oid = "22222222-2222-2222-2222-222222222222";
    private const string StrangerOid = "99999999-9999-9999-9999-999999999999";

    private readonly string _tempDir;
    private readonly WebApplicationFactory<Program> _factory;

    public ServerIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"balda-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Balda:AuthMode"] = "Development",
                        ["Balda:AllowedPlayers:0:ObjectId"] = Player1Oid,
                        ["Balda:AllowedPlayers:0:DisplayName"] = "Артём",
                        ["Balda:AllowedPlayers:0:Slot"] = "1",
                        ["Balda:AllowedPlayers:1:ObjectId"] = Player2Oid,
                        ["Balda:AllowedPlayers:1:DisplayName"] = "Жена",
                        ["Balda:AllowedPlayers:1:Slot"] = "2",
                        ["Storage:Provider"] = "FileSystem",
                        ["Storage:LocalPath"] = _tempDir,
                    });
                });

                builder.ConfigureTestServices(services =>
                {
                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                });
            });
    }

    [Fact]
    public async Task Healthz_IsAnonymousAndOk()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Lobby_Unauthenticated_Returns401()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync("/api/lobby");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Lobby_NonAllowlistedEntraUser_Returns403()
    {
        var client = CreateAuthenticatedClient(StrangerOid, "Stranger");
        var response = await client.GetAsync("/api/lobby");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateGame_MissingCsrfHeader_Returns400()
    {
        var client = CreateAuthenticatedClient(Player1Oid, "Артём");
        var response = await client.PostAsJsonAsync("/api/games", new CreateGameRequest(5));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task FullTwoPlayerLifecycle_IncludingProposalAndIdempotency()
    {
        var p1 = CreateAuthenticatedClient(Player1Oid, "Артём");
        var p2 = CreateAuthenticatedClient(Player2Oid, "Жена");

        // 1. Create 5x5 game
        var createResp = await PostWithCsrfAsync(p1, "/api/games", new CreateGameRequest(5));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var game = (await createResp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;
        Assert.Equal(1, game.Version);
        Assert.True(game.IsMyTurn);

        // 2. Player 1 tries a guaranteed non-dictionary word at (1,0) -> (2,0) without AllowProposal
        var moveCmdId = Guid.NewGuid();
        var checkReq = new SubmitMoveRequest(
            moveCmdId,
            game.Version,
            new CellCoordDto(1, 0),
            "Ъ",
            [new CellCoordDto(1, 0), new CellCoordDto(2, 0)]);

        var checkResp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/moves", checkReq);
        Assert.Equal(HttpStatusCode.BadRequest, checkResp.StatusCode);
        var checkErr = (await checkResp.Content.ReadFromJsonAsync<ApiErrorDto>())!;
        Assert.Equal("word_not_in_dictionary", checkErr.Code);

        var stillActive = (await p1.GetFromJsonAsync<GameSnapshotDto>($"/api/games/{game.GameId}"))!;
        Assert.Equal("Active", stillActive.Status);
        Assert.Equal(1, stillActive.Version);
        Assert.Null(stillActive.PendingProposal);

        // 2b. Player 1 explicitly confirms sending it for opponent checking
        var moveReq = checkReq with { AllowProposal = true };
        var moveResp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/moves", moveReq);
        Assert.Equal(HttpStatusCode.OK, moveResp.StatusCode);
        var proposed = (await moveResp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;
        Assert.Equal("AwaitingApproval", proposed.Status);
        Assert.Equal(2, proposed.Version);

        // 3. Replaying same CommandId is idempotent (no duplicate version bump)
        var replayResp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/moves", moveReq);
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayed = (await replayResp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;
        Assert.Equal(proposed.Version, replayed.Version);

        // 4. Stale ExpectedVersion returns 409 Conflict with LatestSnapshot
        var staleResp = await PostWithCsrfAsync(p2, $"/api/games/{game.GameId}/proposal/resolve",
            new ResolveProposalRequest(Guid.NewGuid(), ExpectedVersion: 1, Approve: true, AddToHouseDictionary: true));
        Assert.Equal(HttpStatusCode.Conflict, staleResp.StatusCode);
        var error = (await staleResp.Content.ReadFromJsonAsync<ApiErrorDto>())!;
        Assert.NotNull(error.LatestSnapshot);
        Assert.Equal(2, error.LatestSnapshot!.Version);

        // 5. Player 2 approves & adds to house dictionary
        var approveResp = await PostWithCsrfAsync(p2, $"/api/games/{game.GameId}/proposal/resolve",
            new ResolveProposalRequest(Guid.NewGuid(), proposed.Version, Approve: true, AddToHouseDictionary: true));
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);
        var afterApprove = (await approveResp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;
        Assert.Equal("Active", afterApprove.Status);
        Assert.Equal(2, afterApprove.Player1.Score);
        Assert.Equal(2, afterApprove.ActiveSlot);

        // 6. House dictionary contains the newly approved word
        var houseResp = await p2.GetAsync("/api/dictionary/custom");
        var house = (await houseResp.Content.ReadFromJsonAsync<HouseDictionaryDto>())!;
        Assert.Contains(proposed.PendingProposal!.Word, house.Words);

        // 7. Two consecutive passes finish the game
        var pass1Resp = await PostWithCsrfAsync(p2, $"/api/games/{game.GameId}/pass",
            new PassTurnRequest(Guid.NewGuid(), afterApprove.Version));
        var afterPass1 = (await pass1Resp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;
        Assert.Equal("Active", afterPass1.Status);

        var pass2Resp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/pass",
            new PassTurnRequest(Guid.NewGuid(), afterPass1.Version));
        var completed = (await pass2Resp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;
        Assert.Equal("Completed", completed.Status);
        Assert.Equal(1, completed.WinnerSlot);
    }

    [Fact]
    public async Task UpdateDisplayName_PersistsAndAppearsInMeAndLobby()
    {
        var p2 = CreateAuthenticatedClient(Player2Oid, "Львенок");

        var invalidResp = await PutWithCsrfAsync(p2, "/api/profile/display-name", new UpdateDisplayNameRequest("   "));
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);

        var tooLongResp = await PutWithCsrfAsync(p2, "/api/profile/display-name", new UpdateDisplayNameRequest(new string('А', 25)));
        Assert.Equal(HttpStatusCode.BadRequest, tooLongResp.StatusCode);

        var okResp = await PutWithCsrfAsync(p2, "/api/profile/display-name", new UpdateDisplayNameRequest("  Юля  "));
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var updated = (await okResp.Content.ReadFromJsonAsync<CurrentUserDto>())!;
        Assert.Equal("Юля", updated.DisplayName);

        var me = (await p2.GetFromJsonAsync<CurrentUserDto>("/api/me"))!;
        Assert.Equal("Юля", me.DisplayName);

        var lobby = (await p2.GetFromJsonAsync<LobbyDto>("/api/lobby"))!;
        Assert.Equal("Юля", lobby.CurrentUser.DisplayName);
    }

    [Fact]
    public async Task UpdatePlayerColor_PersistsAndRejectsInvalidColor()
    {
        var p1 = CreateAuthenticatedClient(Player1Oid, "Артём");

        var invalidResp = await PutWithCsrfAsync(p1, "/api/profile/color", new UpdatePlayerColorRequest("neon"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);

        var okResp = await PutWithCsrfAsync(p1, "/api/profile/color", new UpdatePlayerColorRequest("plum"));
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var updated = (await okResp.Content.ReadFromJsonAsync<CurrentUserDto>())!;
        Assert.Equal("plum", updated.ColorKey);

        var me = (await p1.GetFromJsonAsync<CurrentUserDto>("/api/me"))!;
        Assert.Equal("plum", me.ColorKey);

        var lobby = (await p1.GetFromJsonAsync<LobbyDto>("/api/lobby"))!;
        Assert.Equal("plum", lobby.CurrentUser.ColorKey);
    }

    [Fact]
    public async Task DeleteGame_RemovesFromLobbyAndReturns404()
    {
        var p1 = CreateAuthenticatedClient(Player1Oid, "Артём");
        var createResp = await PostWithCsrfAsync(p1, "/api/games", new CreateGameRequest(5));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var game = (await createResp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;

        var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/games/{game.GameId}");
        deleteReq.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        var deleteResp = await p1.SendAsync(deleteReq);
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        var getResp = await p1.GetAsync($"/api/games/{game.GameId}");
        Assert.Equal(HttpStatusCode.NotFound, getResp.StatusCode);

        var lobby = (await p1.GetFromJsonAsync<LobbyDto>("/api/lobby"))!;
        Assert.DoesNotContain(lobby.ActiveGames, g => g.GameId == game.GameId);
        Assert.DoesNotContain(lobby.CompletedGames, g => g.GameId == game.GameId);
    }

    [Fact]
    public async Task GameChat_SupportsIdempotentSend_Validation_AndCleansUpOnGameDelete()
    {
        var p1 = CreateAuthenticatedClient(Player1Oid, "Артём");
        var p2 = CreateAuthenticatedClient(Player2Oid, "Жена");

        var createResp = await PostWithCsrfAsync(p1, "/api/games", new CreateGameRequest(5));
        var game = (await createResp.Content.ReadFromJsonAsync<GameSnapshotDto>())!;

        var emptyResp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/chat", new SendChatMessageRequest(Guid.NewGuid(), "   "));
        Assert.Equal(HttpStatusCode.BadRequest, emptyResp.StatusCode);

        var msgId = Guid.NewGuid();
        var sendResp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/chat", new SendChatMessageRequest(msgId, "Привет, хорошая партия!"));
        Assert.Equal(HttpStatusCode.OK, sendResp.StatusCode);
        var sent = (await sendResp.Content.ReadFromJsonAsync<ChatMessageDto>())!;
        Assert.Equal("Привет, хорошая партия!", sent.Text);
        Assert.Equal(1, sent.SenderSlot);

        // Retry with same MessageId is idempotent.
        var retryResp = await PostWithCsrfAsync(p1, $"/api/games/{game.GameId}/chat", new SendChatMessageRequest(msgId, "Привет, хорошая партия!"));
        Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);

        var chat = (await p2.GetFromJsonAsync<GameChatDto>($"/api/games/{game.GameId}/chat"))!;
        Assert.Single(chat.Messages);
        Assert.Equal(msgId, chat.Messages[0].MessageId);

        // Delete game cleans up companion chat history.
        var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/games/{game.GameId}");
        deleteReq.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        Assert.Equal(HttpStatusCode.NoContent, (await p1.SendAsync(deleteReq)).StatusCode);

        var afterDeleteChat = await p2.GetAsync($"/api/games/{game.GameId}/chat");
        Assert.Equal(HttpStatusCode.NotFound, afterDeleteChat.StatusCode);
    }

    [Fact]
    public async Task DefineWord_ValidatesInput_AndReturnsLookupDto()
    {
        var p1 = CreateAuthenticatedClient(Player1Oid, "Артём");

        var invalidResp = await p1.GetAsync("/api/dictionary/define/abc123");
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);

        var lookup = (await p1.GetFromJsonAsync<WordDefinitionLookupDto>($"/api/dictionary/define/{Uri.EscapeDataString("кофе")}"))!;
        Assert.Equal("КОФЕ", lookup.Word);
        Assert.False(lookup.IsInHouseDictionary);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/service-worker.js")]
    [InlineData("/manifest.webmanifest")]
    public async Task PwaShellAssets_ReturnNoCacheHeader(string path)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoCache, $"Expected Cache-Control: no-cache for '{path}', got '{response.Headers.CacheControl}'.");
    }

    [Fact]
    public async Task DevLogin_IssuesPersistentCookie_WithThirtyDayExpiry()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var before = DateTimeOffset.UtcNow;
        var response = await client.GetAsync("/auth/dev-login/1");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(response.Headers.TryGetValues(HeaderNames.SetCookie, out var setCookieHeaders));

        var authCookieHeader = Assert.Single(setCookieHeaders, h => h.StartsWith("__balda_dev_auth=", StringComparison.Ordinal));
        var parsed = SetCookieHeaderValue.Parse(authCookieHeader);
        Assert.NotNull(parsed.Expires);

        var lifetime = parsed.Expires!.Value - before;
        Assert.InRange(lifetime, TimeSpan.FromDays(29.9), TimeSpan.FromDays(30.1));
    }

    [Fact]
    public async Task EntraIdAuth_ConfiguresPersistentThirtyDayCookie_AndIgnoresTokenLifetime()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Balda:AuthMode"] = "EntraId",
                ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
                ["AzureAd:TenantId"] = "00000000-0000-0000-0000-000000000001",
                ["AzureAd:ClientId"] = "00000000-0000-0000-0000-000000000002",
                ["AzureAd:CallbackPath"] = "/signin-oidc",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddBaldaAuth(configuration, new StubHostEnvironment(Environments.Production));

        await using var provider = services.BuildServiceProvider();

        var oidcOptions = provider
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        var cookieOptions = provider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);

        Assert.False(oidcOptions.UseTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(30), cookieOptions.ExpireTimeSpan);
        Assert.True(cookieOptions.SlidingExpiration);
        Assert.Null(cookieOptions.Cookie.MaxAge);

        var scheme = new AuthenticationScheme(
            OpenIdConnectDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.DisplayName,
            typeof(OpenIdConnectHandler));
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "Test")], OpenIdConnectDefaults.AuthenticationScheme));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { IsPersistent = false }, OpenIdConnectDefaults.AuthenticationScheme);
        var ticketContext = new TicketReceivedContext(new DefaultHttpContext(), scheme, oidcOptions, ticket);

        await oidcOptions.Events.OnTicketReceived(ticketContext);
        Assert.NotNull(ticketContext.Properties);
        Assert.True(ticketContext.Properties!.IsPersistent);
    }

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Balda.Server.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private HttpClient CreateAuthenticatedClient(string oid, string name)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(TestAuthHandler.OidHeader, oid);
        client.DefaultRequestHeaders.Add(TestAuthHandler.NameHeader, Uri.EscapeDataString(name));
        return client;
    }

    private static Task<HttpResponseMessage> PostWithCsrfAsync<T>(HttpClient client, string url, T body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PutWithCsrfAsync<T>(HttpClient client, string url, T body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add(BaldaConstants.CsrfHeaderName, BaldaConstants.CsrfHeaderValue);
        return client.SendAsync(request);
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestAuth";
        public const string OidHeader = "X-Test-Oid";
        public const string NameHeader = "X-Test-Name";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(OidHeader, out var oid) || string.IsNullOrWhiteSpace(oid))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var displayName = Request.Headers.TryGetValue(NameHeader, out var name)
                ? Uri.UnescapeDataString(name.ToString())
                : "Test";

            var claims = new[]
            {
                new Claim(BaldaAuthConstants.EntraObjectIdClaim, oid.ToString()),
                new Claim(ClaimTypes.Name, displayName),
            };
            var identity = new ClaimsIdentity(claims, SchemeName);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
