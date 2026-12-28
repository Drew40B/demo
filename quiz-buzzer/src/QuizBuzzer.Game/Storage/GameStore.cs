using System.Collections.Immutable;
using QuizBuzzer.Game.Rules;
using StackExchange.Redis;

namespace QuizBuzzer.Game.Storage;

/// <summary>Loads and saves games.</summary>
public interface IGameStore
{
    /// <summary>Saves a new, empty game.</summary>
    Task<GameState> CreateAsync(string gameId);

    /// <summary>Returns the IDs of games that have not ended.</summary>
    Task<IReadOnlyList<string>> ListActiveAsync();

    /// <summary>Returns the ID of the game a buzzer is assigned to, or null.</summary>
    Task<string?> FindGameOfBuzzerAsync(string buzzerId);

    /// <summary>Loads a game, or returns null if it does not exist or has expired.</summary>
    Task<GameState?> FindAsync(string gameId);

    /// <summary>
    /// Applies a change and saves it only if the game has not changed since it was loaded.
    /// Otherwise it reloads the game and applies the change again.
    /// </summary>
    /// <param name="gameId">The game to change.</param>
    /// <param name="change">Returns the new state. It can run more than once, so it must have no side effects.</param>
    Task<GameState> UpdateAsync(string gameId, Func<GameState, GameState> change);

    /// <summary>Records whether a buzzer is connected. If that is news, it counts as a change to its game.</summary>
    Task SetOnlineAsync(string buzzerId, bool online);
}

/// <summary>Loads and saves games in Redis. Nothing is kept in memory between calls.</summary>
/// <remarks>
/// Several copies of the service can change the same game, so saves use optimistic concurrency: instead
/// of locking the game, each save checks that its version is still the one that was loaded. Every
/// change increases the version, including a claim made by ClaimRound.lua. Every change is also announced
/// on <see cref="GameKeys.Changes"/>, so that all copies can send live updates.
/// </remarks>
public sealed partial class GameStore(IConnectionMultiplexer redis, ILogger<GameStore> logger) : IGameStore
{
    /// <summary>How long the final scores of an ended game are kept.</summary>
    public static readonly TimeSpan EndedGameLifetime = TimeSpan.FromHours(24);

    // Conflicts are rare, so reaching this limit means that something is wrong.
    private const int MaxAttempts = 10;

    private static readonly string SetOnlineScript = RedisScripts.Read("SetOnline.lua");

    private readonly IDatabase _db = redis.GetDatabase();

    public async Task<GameState> CreateAsync(string gameId)
    {
        var game = new GameState(gameId) { Version = 1 };
        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.KeyNotExists(new GameKeys(gameId).Game));
        QueueSave(transaction, null, game);

        return await transaction.ExecuteAsync()
            ? game
            : throw new InvalidOperationException($"Game {gameId} already exists.");
    }

    public async Task<IReadOnlyList<string>> ListActiveAsync() =>
        [.. (await _db.SetMembersAsync(GameKeys.ActiveGames)).Select(id => id.ToString())];

    public async Task<string?> FindGameOfBuzzerAsync(string buzzerId) =>
        await _db.StringGetAsync(GameKeys.Buzzer(buzzerId));

    public async Task<GameState?> FindAsync(string gameId)
    {
        var keys = new GameKeys(gameId);

        // One transaction, so that a change cannot land between the reads.
        var transaction = _db.CreateTransaction();
        var gameRead = transaction.HashGetAllAsync(keys.Game);
        var playersRead = transaction.HashGetAllAsync(keys.Players);
        var scoresRead = transaction.HashGetAllAsync(keys.Scores);
        var lockoutsRead = transaction.SetMembersAsync(keys.Lockouts);
        var onlineRead = transaction.SetMembersAsync(GameKeys.OnlineBuzzers);
        await transaction.ExecuteAsync();

        // Redis has no empty hashes, so no fields means no game.
        var fields = (await gameRead).ToDictionary(f => f.Name.ToString(), f => f.Value);
        if (fields.Count == 0)
        {
            return null;
        }

        var scores = (await scoresRead).ToDictionary(s => s.Name.ToString(), s => (int)s.Value);
        var lockouts = (await lockoutsRead).Select(id => id.ToString()).ToHashSet();
        var players = (await playersRead).Select(p =>
        {
            var id = p.Name.ToString();
            return new Player(id, p.Value.ToString(), scores[id], lockouts.Contains(id));
        });

        return new GameState(gameId)
        {
            Version = (long)fields[GameFields.Version],
            QuestionNumber = (int)fields[GameFields.Question],
            Ended = (bool)fields[GameFields.Ended],
            Round = ReadRound(fields),
            Players = players.ToImmutableSortedDictionary(p => p.BuzzerId, p => p, StringComparer.Ordinal),
            OnlineBuzzers = (await onlineRead).Select(id => id.ToString()).ToHashSet(),
        };
    }

    public async Task<GameState> UpdateAsync(string gameId, Func<GameState, GameState> change)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            // Load the game and apply the change in memory. If the rules refuse it, this throws and nothing is saved.
            var before = await FindAsync(gameId) ?? throw new GameRuleException(GameRuleViolation.GameNotFound);
            var after = change(before) with { Version = before.Version + 1 };

            var transaction = _db.CreateTransaction();

            // Redis saves nothing unless every condition added to the transaction holds.
            transaction.AddCondition(
                Condition.HashEqual(new GameKeys(gameId).Game, GameFields.Version, before.Version));
            // A newly assigned buzzer must not be in another game. Remember these conditions, to explain a failure.
            var buzzersFree = after.Players.Keys.Except(before.Players.Keys)
                .Select(id => transaction.AddCondition(Condition.KeyNotExists(GameKeys.Buzzer(id))))
                .ToList();

            QueueSave(transaction, before, after);
            if (await transaction.ExecuteAsync())
            {
                return after;
            }

            // Any other failure means the game changed, possibly after its version was checked, so try again.
            if (buzzersFree.Any(free => !free.WasSatisfied))
            {
                throw new GameRuleException(GameRuleViolation.BuzzerAlreadyAssigned);
            }

            LogConflict(gameId, before.Version, attempt + 1, MaxAttempts);
        }

        throw new InvalidOperationException($"Game {gameId} kept changing; gave up after {MaxAttempts} attempts.");
    }

    public Task SetOnlineAsync(string buzzerId, bool online) => _db.ScriptEvaluateAsync(
        SetOnlineScript,
        [GameKeys.OnlineBuzzers, GameKeys.Buzzer(buzzerId)],
        [buzzerId, online ? 1 : 0, GameKeys.Changes.ToString()]);

    // Commands in a transaction complete only when it executes, so their tasks are not awaited here.
    private static void QueueSave(ITransaction transaction, GameState? before, GameState after)
    {
        var keys = new GameKeys(after.Id);

        // A game is small, so rewrite all of it. Fields that no longer apply disappear.
        _ = transaction.KeyDeleteAsync([keys.Game, keys.Players, keys.Scores, keys.Lockouts]);
        _ = transaction.HashSetAsync(keys.Game, [.. WriteFields(after)]);
        if (!after.Players.IsEmpty)
        {
            var players = after.Players.Values;
            _ = transaction.HashSetAsync(keys.Players, [.. players.Select(p => new HashEntry(p.BuzzerId, p.Name))]);
            _ = transaction.HashSetAsync(keys.Scores, [.. players.Select(p => new HashEntry(p.BuzzerId, p.Score))]);
        }

        foreach (var player in after.Players.Values.Where(p => p.LockedOut))
        {
            _ = transaction.SetAddAsync(keys.Lockouts, player.BuzzerId);
        }

        // Update the buzzer keys only for buzzers that joined or left. Ending the game frees them all,
        // although the players stay in the saved game so that the final scores can be read.
        var assignedBefore = before?.Players.Keys ?? [];
        var assignedAfter = after.Ended ? [] : after.Players.Keys;
        foreach (var buzzerId in assignedAfter.Except(assignedBefore))
        {
            _ = transaction.StringSetAsync(GameKeys.Buzzer(buzzerId), after.Id);
        }

        foreach (var buzzerId in assignedBefore.Except(assignedAfter))
        {
            _ = transaction.KeyDeleteAsync(GameKeys.Buzzer(buzzerId));
        }

        if (after.Ended)
        {
            _ = transaction.SetRemoveAsync(GameKeys.ActiveGames, after.Id);
            foreach (var key in new[] { keys.Game, keys.Players, keys.Scores, keys.Lockouts })
            {
                _ = transaction.KeyExpireAsync(key, EndedGameLifetime);
            }
        }
        else
        {
            _ = transaction.SetAddAsync(GameKeys.ActiveGames, after.Id);
        }

        // Part of the transaction, so a change is announced only if it is saved.
        _ = transaction.PublishAsync(GameKeys.Changes, after.Id);
    }

    // WriteFields and ReadRound are opposites: a missing field means there is no round, or no claim.
    private static IEnumerable<HashEntry> WriteFields(GameState game)
    {
        yield return new(GameFields.Version, game.Version);
        yield return new(GameFields.Question, game.QuestionNumber);
        yield return new(GameFields.Ended, game.Ended);
        if (game.Round is not { } round)
        {
            yield break;
        }

        yield return new(GameFields.RoundId, round.Id);
        if (round.Claim is { } claim)
        {
            yield return new(GameFields.Winner, claim.BuzzerId);
            yield return new(GameFields.ReactionMs, (long)claim.ReactionTime.TotalMilliseconds);
        }
    }

    private static Round? ReadRound(Dictionary<string, RedisValue> fields)
    {
        if (!fields.TryGetValue(GameFields.RoundId, out var roundId))
        {
            return null;
        }

        var claim = fields.TryGetValue(GameFields.Winner, out var winner)
            ? new Claim(winner.ToString(), TimeSpan.FromMilliseconds((long)fields[GameFields.ReactionMs]))
            : null;

        return new Round(roundId.ToString(), claim);
    }

    [LoggerMessage(LogLevel.Information,
        "Game {GameId} changed after version {Version} was loaded, so it was not saved (attempt {Attempt} of {MaxAttempts})")]
    private partial void LogConflict(string gameId, long version, int attempt, int maxAttempts);
}
