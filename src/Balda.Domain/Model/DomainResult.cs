namespace Balda.Domain.Model;

public sealed record DomainError(string Code, string Message)
{
    public static DomainError InvalidBoardSize() =>
        new("invalid_board_size", "Недопустимый размер поля. Выберите 5×5 или 7×7.");

    public static DomainError InvalidSeedWord(int size) =>
        new("invalid_seed_word", $"Стартовое слово должно содержать ровно {size} русских букв.");

    public static DomainError InvalidLetter() =>
        new("invalid_letter", "Введите одну русскую букву.");

    public static DomainError GameNotFound() =>
        new("game_not_found", "Партия не найдена.");

    public static DomainError GameNotActive() =>
        new("game_not_active", "Эта партия уже завершена.");

    public static DomainError ProposalPending() =>
        new("proposal_pending", "Сначала нужно рассмотреть предложенное слово.");

    public static DomainError NoPendingProposal() =>
        new("no_pending_proposal", "Сейчас нет слова на рассмотрении.");

    public static DomainError NotYourTurn() =>
        new("not_your_turn", "Сейчас ход другого игрока.");

    public static DomainError CannotResolveOwnProposal() =>
        new("cannot_resolve_own_proposal", "Подтвердить или отклонить слово должен соперник.");

    public static DomainError CellOutOfBounds() =>
        new("cell_out_of_bounds", "Выбранная клетка находится вне поля.");

    public static DomainError CellOccupied() =>
        new("cell_occupied", "Эта клетка уже занята.");

    public static DomainError CellNotAdjacent() =>
        new("cell_not_adjacent", "Новую букву можно поставить только рядом с уже занятой клеткой.");

    public static DomainError PathTooShort() =>
        new("path_too_short", "Слово должно состоять минимум из 2 букв.");

    public static DomainError PathNotOrthogonal() =>
        new("path_not_orthogonal", "Соединяйте только соседние клетки по горизонтали или вертикали.");

    public static DomainError PathHasDuplicates() =>
        new("path_has_duplicates", "Нельзя использовать одну и ту же клетку дважды в одном слове.");

    public static DomainError PathMissingNewLetter() =>
        new("path_missing_new_letter", "Слово обязательно должно включать новую букву.");

    public static DomainError PathContainsEmptyCell() =>
        new("path_contains_empty_cell", "Все клетки выбранного слова должны содержать буквы.");

    public static DomainError WordAlreadyUsed(string word) =>
        new("word_already_used", $"Слово «{word}» уже было использовано в этой партии.");

    public static DomainError ForbiddenPlayer() =>
        new("forbidden_player", "Вы не участвуете в этой партии.");

    public static DomainError VersionConflict() =>
        new("version_conflict", "Партия уже обновилась на другом устройстве. Состояние синхронизировано.");

    public static DomainError InvalidWord() =>
        new("invalid_word", "Слово должно содержать только русские буквы.");

    public static DomainError InvalidDisplayName() =>
        new("invalid_display_name", "Имя должно содержать от 1 до 24 символов.");

    public static DomainError InvalidPlayerColor() =>
        new("invalid_player_color", "Выбран недопустимый цвет игрока.");

    public static DomainError WordNotInDictionary(string word) =>
        new("word_not_in_dictionary", $"Слова «{word}» нет в словаре.");

    public static DomainError InvalidChatMessage() =>
        new("invalid_chat_message", $"Сообщение должно содержать от 1 до {ChatRules.MaxMessageLength} символов.");
}

public sealed class DomainResult<T>
{
    private DomainResult(T? value, DomainError? error)
    {
        Value = value;
        Error = error;
    }

    public bool IsSuccess => Error is null;
    public T? Value { get; }
    public DomainError? Error { get; }

    public static DomainResult<T> Success(T value) => new(value, null);
    public static DomainResult<T> Failure(DomainError error) => new(default, error);
}
