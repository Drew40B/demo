using QuizBuzzer.Contracts;
using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Gateway;

/// <summary>Works out what each buzzer should show, and which buzzers need to be told.</summary>
/// <remarks>
/// Each method returns the states to publish. Nothing is returned before the first snapshot, because until then a
/// buzzer that seems unassigned may be in a game.
/// </remarks>
public sealed class BuzzerStates
{
    private static readonly Dictionary<string, BuzzerState> Nothing = [];

    // Games that have not ended.
    private readonly Dictionary<string, GameView> _games = [];

    // Every buzzer that has been online or in a game, with the last state returned for it, if any.
    private readonly Dictionary<string, BuzzerState?> _buzzers = [];

    private bool _hasSnapshot;

    /// <summary>Applies an update from the game service. Returns only the states that changed.</summary>
    public IReadOnlyDictionary<string, BuzzerState> Update(GamesUpdate update)
    {
        if (update.Snapshot)
        {
            // Any game that is missing from the snapshot has ended.
            _games.Clear();
            _hasSnapshot = true;
        }

        foreach (var game in update.Games)
        {
            if (game.Ended)
            {
                _games.Remove(game.GameId);
            }
            else
            {
                _games[game.GameId] = game;
            }
        }

        return TakeChanges();
    }

    /// <summary>Returns the state of a buzzer that has just come online, even if it has not changed.</summary>
    /// <remarks>
    /// The state that the broker kept for it may be old, if its game ended while the gateway was not running.
    /// </remarks>
    public IReadOnlyDictionary<string, BuzzerState> Repeat(string buzzerId)
    {
        _buzzers[buzzerId] = null;

        return TakeChanges();
    }

    /// <summary>Returns every state, for a broker that may have missed some.</summary>
    public IReadOnlyDictionary<string, BuzzerState> RepeatAll()
    {
        foreach (var buzzerId in _buzzers.Keys)
        {
            _buzzers[buzzerId] = null;
        }

        return TakeChanges();
    }

    private Dictionary<string, BuzzerState> TakeChanges()
    {
        if (!_hasSnapshot)
        {
            return Nothing;
        }

        var current = new Dictionary<string, BuzzerState>();
        foreach (var game in _games.Values)
        {
            foreach (var player in game.Players)
            {
                current[player.BuzzerId] = GetState(game, player);
                _buzzers.TryAdd(player.BuzzerId, null);
            }
        }

        var changes = new Dictionary<string, BuzzerState>();
        foreach (var (buzzerId, last) in _buzzers)
        {
            var state = current.GetValueOrDefault(buzzerId, BuzzerState.Unassigned);
            if (state != last)
            {
                changes[buzzerId] = state;
            }
        }

        foreach (var (buzzerId, state) in changes)
        {
            _buzzers[buzzerId] = state;
        }

        return changes;
    }

    private static BuzzerState GetState(GameView game, PlayerView player) => new(
        Assigned: true,
        RoundId: game.Round?.RoundId,
        Open: game.Round is { Winner: null } && !player.LockedOut,
        Led: game.Round?.Winner?.BuzzerId == player.BuzzerId);
}
