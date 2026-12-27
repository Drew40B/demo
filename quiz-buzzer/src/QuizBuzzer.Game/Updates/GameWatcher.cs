using System.Runtime.CompilerServices;
using QuizBuzzer.Game.Rules;
using QuizBuzzer.Game.Storage;

namespace QuizBuzzer.Game.Updates;

/// <summary>Follows games as they change.</summary>
public interface IGameWatcher
{
    /// <summary>
    /// Returns a game's current state, then its new state after each change. Finishes when the game ends.
    /// Throws <see cref="GameRuleException"/> if the game does not exist.
    /// </summary>
    IAsyncEnumerable<GameState> WatchGameAsync(string gameId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns every game that has not ended, which may be none, then the changed games after each change.
    /// A game is returned once more when it ends. Never finishes.
    /// </summary>
    IAsyncEnumerable<IReadOnlyList<GameState>> WatchAllGamesAsync(CancellationToken cancellationToken);
}

/// <summary>Reloads games from Redis when they are announced as changed.</summary>
/// <remarks>
/// Announcements only say where to look. The state always comes from the store, and is returned only if
/// its version is newer than the last one, so repeated or combined announcements do no harm.
/// Both methods subscribe before the first load, so that no change can fall between the two.
/// </remarks>
public sealed partial class GameWatcher(IGameStore store, IGameChangeFeed feed, ILogger<GameWatcher> logger)
    : IGameWatcher
{
    public async IAsyncEnumerable<GameState> WatchGameAsync(
        string gameId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var changes = await feed.SubscribeAsync();
        var game = await store.FindAsync(gameId) ?? throw new GameRuleException(GameRuleViolation.GameNotFound);
        yield return game;

        while (!game.Ended)
        {
            var changed = await changes.WaitAsync(cancellationToken);
            if (changed.Count > 0 && !changed.Contains(gameId))
            {
                continue;
            }

            var latest = await store.FindAsync(gameId) ?? throw new GameRuleException(GameRuleViolation.GameNotFound);
            if (latest.Version > game.Version)
            {
                if (changed.Count == 0)
                {
                    LogFoundByRecheck(gameId, latest.Version);
                }

                game = latest;
                yield return game;
            }
        }
    }

    public async IAsyncEnumerable<IReadOnlyList<GameState>> WatchAllGamesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var changes = await feed.SubscribeAsync();

        // The version last returned for each game that has not ended.
        var versions = new Dictionary<string, long>();
        yield return await LoadChangedAsync(await store.ListActiveAsync(), versions);

        while (true)
        {
            var changed = await changes.WaitAsync(cancellationToken);

            // When rechecking, include the known games, because one that has ended is no longer listed as active.
            var updates = await LoadChangedAsync(
                changed.Count > 0 ? changed : (await store.ListActiveAsync()).Union(versions.Keys), versions);
            if (updates.Count > 0)
            {
                if (changed.Count == 0)
                {
                    foreach (var game in updates)
                    {
                        LogFoundByRecheck(game.Id, game.Version);
                    }
                }

                yield return updates;
            }
        }
    }

    // Loads games, returns those that are new or have changed, and records their versions.
    private async Task<IReadOnlyList<GameState>> LoadChangedAsync(
        IEnumerable<string> gameIds, Dictionary<string, long> versions)
    {
        var updates = new List<GameState>();
        foreach (var game in await Task.WhenAll(gameIds.Select(store.FindAsync)))
        {
            if (game is null)
            {
                continue;
            }

            // An ended game matters only to a listener that knew about it, and only once.
            var isUpdate = game.Ended
                ? versions.Remove(game.Id)
                : game.Version > versions.GetValueOrDefault(game.Id);
            if (!isUpdate)
            {
                continue;
            }

            updates.Add(game);
            if (!game.Ended)
            {
                versions[game.Id] = game.Version;
            }
        }

        return updates;
    }

    // Occasionally the announcement is only a moment behind. If this is frequent, announcements are being lost.
    [LoggerMessage(LogLevel.Warning, "Version {Version} of game {GameId} was found by a recheck, not an announcement")]
    private partial void LogFoundByRecheck(string gameId, long version);
}
