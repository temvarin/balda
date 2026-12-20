using Balda.Domain.Model;
using Balda.Domain.Ports;
using Microsoft.Extensions.Options;

namespace Balda.Infrastructure.Users;

public sealed class BaldaPlayersOptions
{
    public const string SectionName = "Balda";

    public List<AllowedPlayerOption> AllowedPlayers { get; set; } = [];
}

public sealed class AllowedPlayerOption
{
    public string ObjectId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int Slot { get; set; }
}

public sealed class ConfiguredUserDirectory : IUserDirectory
{
    private readonly PlayerProfile _player1;
    private readonly PlayerProfile _player2;
    private readonly Dictionary<string, PlayerProfile> _byId;

    public ConfiguredUserDirectory(IOptions<BaldaPlayersOptions> options)
    {
        var configured = options.Value.AllowedPlayers;
        if (configured.Count != 2)
        {
            throw new InvalidOperationException(
                $"Balda:AllowedPlayers must contain exactly 2 allowlisted Entra ID users, got {configured.Count}.");
        }

        var slot1 = configured.SingleOrDefault(p => p.Slot == 1)
            ?? throw new InvalidOperationException("Balda:AllowedPlayers must include a user with Slot = 1.");
        var slot2 = configured.SingleOrDefault(p => p.Slot == 2)
            ?? throw new InvalidOperationException("Balda:AllowedPlayers must include a user with Slot = 2.");

        if (string.IsNullOrWhiteSpace(slot1.ObjectId) || string.IsNullOrWhiteSpace(slot2.ObjectId))
        {
            throw new InvalidOperationException("Both allowed players must have a non-empty ObjectId.");
        }

        if (string.Equals(slot1.ObjectId.Trim(), slot2.ObjectId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The two allowed players must have distinct ObjectIds.");
        }

        _player1 = new PlayerProfile(
            new PlayerId(slot1.ObjectId.Trim()),
            string.IsNullOrWhiteSpace(slot1.DisplayName) ? "Игрок 1" : slot1.DisplayName.Trim(),
            PlayerSlot.Player1);

        _player2 = new PlayerProfile(
            new PlayerId(slot2.ObjectId.Trim()),
            string.IsNullOrWhiteSpace(slot2.DisplayName) ? "Игрок 2" : slot2.DisplayName.Trim(),
            PlayerSlot.Player2);

        _byId = new Dictionary<string, PlayerProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [_player1.Id.Value] = _player1,
            [_player2.Id.Value] = _player2,
        };
    }

    public PlayerProfile? TryGetPlayer(PlayerId playerId) =>
        _byId.TryGetValue(playerId.Value, out var profile) ? profile : null;

    public IReadOnlyList<PlayerProfile> GetAllPlayers() => [_player1, _player2];

    public PlayerProfile GetPlayerBySlot(PlayerSlot slot) =>
        slot == PlayerSlot.Player1 ? _player1 : _player2;

    public PlayerProfile GetOpponent(PlayerSlot slot) =>
        slot == PlayerSlot.Player1 ? _player2 : _player1;
}
