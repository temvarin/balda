using Balda.Application;
using Balda.Application.Handlers;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Balda.Application.Tests;

public sealed class HandlerTests
{
    private static readonly PlayerProfile P1 = new(new PlayerId("p1"), "Артём", PlayerSlot.Player1);
    private static readonly PlayerProfile P2 = new(new PlayerId("p2"), "Жена", PlayerSlot.Player2);

    [Fact]
    public async Task SubmitMove_UnknownWord_ProposesAndApprovalAddsToHouseDictionary()
    {
        var repo = new InMemoryGameRepository();
        var dict = new FakeWordDictionary(["БАЛДА", "ЛАД"]);
        var house = new InMemoryHouseDictionaryStore();
        var notifier = new RecordingNotifier();
        var push = new RecordingPushService();
        var users = new TwoUserDirectory(P1, P2);
        var time = TimeProvider.System;

        var create = new CreateGameHandler(repo, dict, users, notifier, push, time, NullLogger<CreateGameHandler>.Instance);
        var submit = new SubmitMoveHandler(repo, dict, house, notifier, push, time, NullLogger<SubmitMoveHandler>.Instance);
        var resolve = new ResolveProposalHandler(repo, house, notifier, push, time, NullLogger<ResolveProposalHandler>.Instance);

        var game = (await create.HandleAsync(P1.Id, 5)).Value!;
        Assert.Equal("БАЛДА", game.SeedWord);

        // Place 'М' at (1,1) and spell М(1,1) -> А(2,1) -> Л(2,2) ("МАЛ", not in fake dict)
        // First submit without AllowProposal: should notify without mutating or pushing
        var checkResult = await submit.HandleAsync(new SubmitMoveInput(
            game.Id,
            P1.Id,
            Guid.NewGuid(),
            game.Version,
            new CellCoord(1, 1),
            "М",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)]));

        Assert.False(checkResult.IsSuccess);
        Assert.Equal(FailureKind.Validation, checkResult.Error!.Kind);
        Assert.Equal("word_not_in_dictionary", checkResult.Error.Code);
        Assert.Equal(0, push.ProposalCount);
        var unchanged = (await repo.GetAsync(game.Id))!.Value;
        Assert.Equal(GameStatus.Active, unchanged.Status);
        Assert.Equal(1, unchanged.Version);

        // Confirm sending for opponent checking
        var proposedResult = await submit.HandleAsync(new SubmitMoveInput(
            game.Id,
            P1.Id,
            Guid.NewGuid(),
            game.Version,
            new CellCoord(1, 1),
            "М",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            AllowProposal: true));

        Assert.True(proposedResult.IsSuccess);
        Assert.Equal(GameStatus.AwaitingApproval, proposedResult.Value!.Status);
        Assert.Equal(1, push.ProposalCount);

        var resolvedResult = await resolve.HandleAsync(new ResolveProposalInput(
            game.Id,
            P2.Id,
            Guid.NewGuid(),
            proposedResult.Value.Version,
            Approve: true,
            AddToHouseDictionary: true));

        Assert.True(resolvedResult.IsSuccess);
        Assert.Equal(GameStatus.Active, resolvedResult.Value!.Status);
        Assert.True(await house.ContainsAsync("МАЛ"));
    }

    [Fact]
    public async Task SubmitMove_StaleExpectedVersion_ReturnsConflictWithLatestGame()
    {
        var repo = new InMemoryGameRepository();
        var dict = new FakeWordDictionary(["БАЛДА"]);
        var house = new InMemoryHouseDictionaryStore();
        var notifier = new RecordingNotifier();
        var push = new RecordingPushService();
        var users = new TwoUserDirectory(P1, P2);
        var time = TimeProvider.System;

        var create = new CreateGameHandler(repo, dict, users, notifier, push, time, NullLogger<CreateGameHandler>.Instance);
        var submit = new SubmitMoveHandler(repo, dict, house, notifier, push, time, NullLogger<SubmitMoveHandler>.Instance);

        var game = (await create.HandleAsync(P1.Id, 5)).Value!;

        var result = await submit.HandleAsync(new SubmitMoveInput(
            game.Id,
            P1.Id,
            Guid.NewGuid(),
            ExpectedVersion: 99,
            new CellCoord(1, 1),
            "Б",
            [new CellCoord(1, 1), new CellCoord(2, 1)]));

        Assert.False(result.IsSuccess);
        Assert.Equal(FailureKind.Conflict, result.Error!.Kind);
        Assert.NotNull(result.Error.LatestGame);
        Assert.Equal(game.Version, result.Error.LatestGame!.Version);
    }

    private sealed class InMemoryGameRepository : IGameRepository
    {
        private readonly Dictionary<GameId, (Game Game, string ETag)> _store = [];

        public Task<StoredDocument<Game>?> GetAsync(GameId id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.TryGetValue(id, out var entry) ? new StoredDocument<Game>(entry.Game, entry.ETag) : null);

        public Task<string> CreateAsync(Game game, CancellationToken cancellationToken = default)
        {
            var etag = $"\"v{game.Version}\"";
            _store[game.Id] = (game, etag);
            return Task.FromResult(etag);
        }

        public Task<string> SaveAsync(Game game, string expectedETag, CancellationToken cancellationToken = default)
        {
            if (!_store.TryGetValue(game.Id, out var existing) || existing.ETag != expectedETag)
            {
                throw new ConcurrencyConflictException();
            }

            var etag = $"\"v{game.Version}\"";
            _store[game.Id] = (game, etag);
            return Task.FromResult(etag);
        }

        public Task<bool> DeleteAsync(GameId id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.Remove(id));

        public Task<IReadOnlyList<GameSummary>> ListSummariesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GameSummary>>(_store.Values.Select(v => new GameSummary(
                v.Game.Id, v.Game.BoardSize, v.Game.SeedWord, v.Game.Status, v.Game.Version,
                v.Game.Player1, v.Game.Player2, v.Game.Player1Score, v.Game.Player2Score,
                v.Game.ActiveSlot, v.Game.PendingProposal?.ProposedBy, v.Game.PendingProposal?.Word,
                v.Game.WinnerSlot, v.Game.Board.ToFlatString(), v.Game.UpdatedAtUtc)).ToArray());
    }

    private sealed class FakeWordDictionary(IEnumerable<string> words) : IWordDictionary
    {
        private readonly HashSet<string> _words = words.ToHashSet(StringComparer.Ordinal);
        public int WordCount => _words.Count;
        public bool Contains(string normalizedWord) => _words.Contains(normalizedWord);
        public string PickSeedWord(BoardSize size, IReadOnlySet<string> recentlyUsedSeeds) => "БАЛДА";
    }

    private sealed class InMemoryHouseDictionaryStore : IHouseDictionaryStore
    {
        private readonly HashSet<string> _words = new(StringComparer.Ordinal);
        public Task<IReadOnlyList<string>> GetWordsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(_words.ToArray());
        public Task<bool> ContainsAsync(string normalizedWord, CancellationToken cancellationToken = default) =>
            Task.FromResult(_words.Contains(normalizedWord));
        public Task AddWordAsync(string normalizedWord, CancellationToken cancellationToken = default)
        {
            _words.Add(normalizedWord);
            return Task.CompletedTask;
        }
        public Task RemoveWordAsync(string normalizedWord, CancellationToken cancellationToken = default)
        {
            _words.Remove(normalizedWord);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingNotifier : IGameNotifier
    {
        public int Count { get; private set; }
        public Task NotifyGameUpdatedAsync(Game game, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.CompletedTask;
        }
        public Task NotifyGameDeletedAsync(GameId gameId, PlayerId player1Id, PlayerId player2Id, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task NotifyProfilesUpdatedAsync(PlayerId player1Id, PlayerId player2Id, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task NotifyChatMessageAsync(GameId gameId, PlayerId player1Id, PlayerId player2Id, ChatMessage message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingPushService : IPushNotificationService
    {
        public int ProposalCount { get; private set; }
        public string? GetVapidPublicKey() => null;
        public Task NotifyTurnAsync(PlayerId recipient, GameId gameId, string body, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task NotifyProposalAsync(PlayerId recipient, GameId gameId, string proposerName, string word, CancellationToken cancellationToken = default)
        {
            ProposalCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class TwoUserDirectory(PlayerProfile p1, PlayerProfile p2) : IUserDirectory
    {
        public PlayerProfile? TryGetPlayer(PlayerId playerId) =>
            playerId == p1.Id ? p1 : playerId == p2.Id ? p2 : null;
        public IReadOnlyList<PlayerProfile> GetAllPlayers() => [p1, p2];
        public PlayerProfile GetPlayerBySlot(PlayerSlot slot) => slot == PlayerSlot.Player1 ? p1 : p2;
        public PlayerProfile GetOpponent(PlayerSlot slot) => slot == PlayerSlot.Player1 ? p2 : p1;
    }
}
