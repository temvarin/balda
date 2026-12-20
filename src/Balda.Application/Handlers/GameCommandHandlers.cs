using Balda.Domain.Model;
using Balda.Domain.Ports;
using Microsoft.Extensions.Logging;

namespace Balda.Application.Handlers;

public sealed class CreateGameHandler(
    IGameRepository gameRepository,
    IWordDictionary wordDictionary,
    IUserDirectory userDirectory,
    IGameNotifier gameNotifier,
    IPushNotificationService pushNotifications,
    TimeProvider timeProvider,
    ILogger<CreateGameHandler> logger)
{
    public async Task<AppResult<Game>> HandleAsync(
        PlayerId creatorId,
        int rawBoardSize,
        CancellationToken cancellationToken = default)
    {
        if (rawBoardSize is not (5 or 7))
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.InvalidBoardSize()));
        }

        var creator = userDirectory.TryGetPlayer(creatorId);
        if (creator is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        var boardSize = (BoardSize)rawBoardSize;
        var summaries = await gameRepository.ListSummariesAsync(cancellationToken);
        var usedSeeds = summaries
            .Where(s => s.BoardSize == boardSize)
            .Select(s => s.SeedWord)
            .ToHashSet(StringComparer.Ordinal);

        var seedWord = wordDictionary.PickSeedWord(boardSize, usedSeeds);
        var player1 = userDirectory.GetPlayerBySlot(PlayerSlot.Player1);
        var player2 = userDirectory.GetPlayerBySlot(PlayerSlot.Player2);

        var startResult = Game.Start(
            GameId.NewId(),
            boardSize,
            seedWord,
            player1,
            player2,
            creator.Slot,
            timeProvider.GetUtcNow());

        if (!startResult.IsSuccess)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(startResult.Error!));
        }

        var game = startResult.Value!;
        await gameRepository.CreateAsync(game, cancellationToken);
        AppLogs.GameCreated(logger, game.Id.Value, rawBoardSize, game.SeedWord);

        await gameNotifier.NotifyGameUpdatedAsync(game, cancellationToken);

        var opponent = userDirectory.GetOpponent(creator.Slot);
        await pushNotifications.NotifyTurnAsync(
            opponent.Id,
            game.Id,
            $"{creator.DisplayName} начал(а) новую партию {rawBoardSize}×{rawBoardSize} («{game.SeedWord}»).",
            cancellationToken);

        return AppResult<Game>.Success(game);
    }
}

public sealed class SubmitMoveHandler(
    IGameRepository gameRepository,
    IWordDictionary wordDictionary,
    IHouseDictionaryStore houseDictionary,
    IGameNotifier gameNotifier,
    IPushNotificationService pushNotifications,
    TimeProvider timeProvider,
    ILogger<SubmitMoveHandler> logger)
{
    public async Task<AppResult<Game>> HandleAsync(
        SubmitMoveInput input,
        CancellationToken cancellationToken = default)
    {
        var stored = await gameRepository.GetAsync(input.GameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        var current = stored.Value;
        if (input.CommandId != Guid.Empty && current.LastProcessedCommandId == input.CommandId)
        {
            return AppResult<Game>.Success(current);
        }

        if (input.ExpectedVersion != current.Version)
        {
            return AppResult<Game>.Failure(AppError.ConflictWithLatest(current));
        }

        // First validate board geometry & rules before hitting house dictionary storage.
        var provisional = current.SubmitMove(
            input.ActorId,
            input.Placement,
            input.Letter,
            input.Path,
            isKnownWord: false,
            input.CommandId,
            timeProvider.GetUtcNow());

        if (!provisional.IsSuccess)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(provisional.Error!));
        }

        var proposedWord = provisional.Value!.PendingProposal!.Word;
        var isKnown = wordDictionary.Contains(proposedWord)
            || await houseDictionary.ContainsAsync(proposedWord, cancellationToken);

        if (!isKnown && !input.AllowProposal)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.WordNotInDictionary(proposedWord)));
        }

        var nextGame = isKnown
            ? current.SubmitMove(
                input.ActorId,
                input.Placement,
                input.Letter,
                input.Path,
                isKnownWord: true,
                input.CommandId,
                timeProvider.GetUtcNow()).Value!
            : provisional.Value!;

        try
        {
            await gameRepository.SaveAsync(nextGame, stored.ETag, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            AppLogs.ConcurrencyConflict(logger, current.Id.Value);
            var latest = await gameRepository.GetAsync(input.GameId, cancellationToken);
            return latest is not null
                ? AppResult<Game>.Failure(AppError.ConflictWithLatest(latest.Value))
                : AppResult<Game>.Failure(AppError.FromDomain(DomainError.VersionConflict()));
        }

        var actorSlot = current.FindSlot(input.ActorId)!.Value;
        var actor = current.GetPlayer(actorSlot);
        var opponent = current.GetPlayer(actorSlot.Opponent());

        if (isKnown)
        {
            AppLogs.WordCommitted(logger, nextGame.Id.Value, nextGame.Version, proposedWord, proposedWord.Length, (int)actorSlot);
            await gameNotifier.NotifyGameUpdatedAsync(nextGame, cancellationToken);

            var body = nextGame.Status == GameStatus.Completed
                ? $"{actor.DisplayName} сыграл(а) «{proposedWord}» (+{proposedWord.Length}). Партия завершена!"
                : $"{actor.DisplayName} сыграл(а) «{proposedWord}» (+{proposedWord.Length}). Ваш ход!";
            await pushNotifications.NotifyTurnAsync(opponent.Id, nextGame.Id, body, cancellationToken);
        }
        else
        {
            AppLogs.WordProposed(logger, nextGame.Id.Value, nextGame.Version, proposedWord, (int)actorSlot);
            await gameNotifier.NotifyGameUpdatedAsync(nextGame, cancellationToken);
            await pushNotifications.NotifyProposalAsync(opponent.Id, nextGame.Id, actor.DisplayName, proposedWord, cancellationToken);
        }

        return AppResult<Game>.Success(nextGame);
    }
}

public sealed class ResolveProposalHandler(
    IGameRepository gameRepository,
    IHouseDictionaryStore houseDictionary,
    IGameNotifier gameNotifier,
    IPushNotificationService pushNotifications,
    TimeProvider timeProvider,
    ILogger<ResolveProposalHandler> logger)
{
    public async Task<AppResult<Game>> HandleAsync(
        ResolveProposalInput input,
        CancellationToken cancellationToken = default)
    {
        var stored = await gameRepository.GetAsync(input.GameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        var current = stored.Value;
        if (input.CommandId != Guid.Empty && current.LastProcessedCommandId == input.CommandId)
        {
            return AppResult<Game>.Success(current);
        }

        if (input.ExpectedVersion != current.Version)
        {
            return AppResult<Game>.Failure(AppError.ConflictWithLatest(current));
        }

        var pending = current.PendingProposal;
        var resolved = current.ResolveProposal(input.ActorId, input.Approve, input.CommandId, timeProvider.GetUtcNow());
        if (!resolved.IsSuccess)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(resolved.Error!));
        }

        var nextGame = resolved.Value!;

        try
        {
            await gameRepository.SaveAsync(nextGame, stored.ETag, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            AppLogs.ConcurrencyConflict(logger, current.Id.Value);
            var latest = await gameRepository.GetAsync(input.GameId, cancellationToken);
            return latest is not null
                ? AppResult<Game>.Failure(AppError.ConflictWithLatest(latest.Value))
                : AppResult<Game>.Failure(AppError.FromDomain(DomainError.VersionConflict()));
        }

        if (input.Approve && input.AddToHouseDictionary && pending is not null)
        {
            await houseDictionary.AddWordAsync(pending.Word, cancellationToken);
        }

        AppLogs.ProposalResolved(logger, nextGame.Id.Value, nextGame.Version, input.Approve, input.AddToHouseDictionary);
        await gameNotifier.NotifyGameUpdatedAsync(nextGame, cancellationToken);

        if (pending is not null)
        {
            var resolver = nextGame.GetPlayer(pending.ProposedBy.Opponent());
            var proposer = nextGame.GetPlayer(pending.ProposedBy);
            var body = input.Approve
                ? $"{resolver.DisplayName} засчитал(а) слово «{pending.Word}» (+{pending.Points})."
                : $"{resolver.DisplayName} отклонил(а) слово «{pending.Word}». Попробуйте другое слово!";
            await pushNotifications.NotifyTurnAsync(proposer.Id, nextGame.Id, body, cancellationToken);
        }

        return AppResult<Game>.Success(nextGame);
    }
}

public sealed class PassTurnHandler(
    IGameRepository gameRepository,
    IGameNotifier gameNotifier,
    IPushNotificationService pushNotifications,
    TimeProvider timeProvider,
    ILogger<PassTurnHandler> logger)
{
    public async Task<AppResult<Game>> HandleAsync(
        GameActionInput input,
        CancellationToken cancellationToken = default)
    {
        var stored = await gameRepository.GetAsync(input.GameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        var current = stored.Value;
        if (input.CommandId != Guid.Empty && current.LastProcessedCommandId == input.CommandId)
        {
            return AppResult<Game>.Success(current);
        }

        if (input.ExpectedVersion != current.Version)
        {
            return AppResult<Game>.Failure(AppError.ConflictWithLatest(current));
        }

        var result = current.PassTurn(input.ActorId, input.CommandId, timeProvider.GetUtcNow());
        if (!result.IsSuccess)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(result.Error!));
        }

        var nextGame = result.Value!;
        try
        {
            await gameRepository.SaveAsync(nextGame, stored.ETag, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            AppLogs.ConcurrencyConflict(logger, current.Id.Value);
            var latest = await gameRepository.GetAsync(input.GameId, cancellationToken);
            return latest is not null
                ? AppResult<Game>.Failure(AppError.ConflictWithLatest(latest.Value))
                : AppResult<Game>.Failure(AppError.FromDomain(DomainError.VersionConflict()));
        }

        await gameNotifier.NotifyGameUpdatedAsync(nextGame, cancellationToken);

        var actorSlot = current.FindSlot(input.ActorId)!.Value;
        var actor = current.GetPlayer(actorSlot);
        var opponent = current.GetPlayer(actorSlot.Opponent());
        var body = nextGame.Status == GameStatus.Completed
            ? $"{actor.DisplayName} пропустил(а) ход. Партия завершена после двух пропусков!"
            : $"{actor.DisplayName} пропустил(а) ход. Ваш ход!";
        await pushNotifications.NotifyTurnAsync(opponent.Id, nextGame.Id, body, cancellationToken);

        return AppResult<Game>.Success(nextGame);
    }
}

public sealed class ResignGameHandler(
    IGameRepository gameRepository,
    IGameNotifier gameNotifier,
    IPushNotificationService pushNotifications,
    TimeProvider timeProvider,
    ILogger<ResignGameHandler> logger)
{
    public async Task<AppResult<Game>> HandleAsync(
        GameActionInput input,
        CancellationToken cancellationToken = default)
    {
        var stored = await gameRepository.GetAsync(input.GameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        var current = stored.Value;
        if (input.CommandId != Guid.Empty && current.LastProcessedCommandId == input.CommandId)
        {
            return AppResult<Game>.Success(current);
        }

        if (input.ExpectedVersion != current.Version)
        {
            return AppResult<Game>.Failure(AppError.ConflictWithLatest(current));
        }

        var result = current.Resign(input.ActorId, input.CommandId, timeProvider.GetUtcNow());
        if (!result.IsSuccess)
        {
            return AppResult<Game>.Failure(AppError.FromDomain(result.Error!));
        }

        var nextGame = result.Value!;
        try
        {
            await gameRepository.SaveAsync(nextGame, stored.ETag, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            AppLogs.ConcurrencyConflict(logger, current.Id.Value);
            var latest = await gameRepository.GetAsync(input.GameId, cancellationToken);
            return latest is not null
                ? AppResult<Game>.Failure(AppError.ConflictWithLatest(latest.Value))
                : AppResult<Game>.Failure(AppError.FromDomain(DomainError.VersionConflict()));
        }

        await gameNotifier.NotifyGameUpdatedAsync(nextGame, cancellationToken);

        var actorSlot = current.FindSlot(input.ActorId)!.Value;
        var actor = current.GetPlayer(actorSlot);
        var opponent = current.GetPlayer(actorSlot.Opponent());
        await pushNotifications.NotifyTurnAsync(
            opponent.Id,
            nextGame.Id,
            $"{actor.DisplayName} сдался(лась). Победа за вами!",
            cancellationToken);

        return AppResult<Game>.Success(nextGame);
    }
}

public sealed class DeleteGameHandler(
    IGameRepository gameRepository,
    IGameChatRepository chatRepository,
    IUserDirectory userDirectory,
    IGameNotifier gameNotifier,
    ILogger<DeleteGameHandler> logger)
{
    public async Task<AppResult<bool>> HandleAsync(
        GameId gameId,
        PlayerId actorId,
        CancellationToken cancellationToken = default)
    {
        var actor = userDirectory.TryGetPlayer(actorId);
        if (actor is null)
        {
            return AppResult<bool>.Failure(AppError.FromDomain(DomainError.ForbiddenPlayer()));
        }

        var stored = await gameRepository.GetAsync(gameId, cancellationToken);
        if (stored is null)
        {
            return AppResult<bool>.Failure(AppError.FromDomain(DomainError.GameNotFound()));
        }

        var game = stored.Value;
        await gameRepository.DeleteAsync(gameId, cancellationToken);
        await chatRepository.DeleteAsync(gameId, cancellationToken);
        AppLogs.GameDeleted(logger, gameId.Value, (int)actor.Slot);
        await gameNotifier.NotifyGameDeletedAsync(game.Id, game.Player1.Id, game.Player2.Id, cancellationToken);
        return AppResult<bool>.Success(true);
    }
}
