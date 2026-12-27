using System.Collections.Concurrent;
using Grpc.Core;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Web.Games;

/// <summary>The latest state of every game, for all open pages.</summary>
public interface IGameFeed
{
    /// <summary>Games that have not ended.</summary>
    IReadOnlyCollection<GameView> Games { get; }

    /// <summary>Whether updates are arriving. If not, the games may be out of date.</summary>
    bool IsLive { get; }

    /// <summary>
    /// Called with a game that has changed or ended, or with null if anything may have changed. Can come from any thread.
    /// </summary>
    event Action<GameView?>? Changed;

    /// <summary>Returns a game, including one that ended in the last 24 hours, or null if there is none.</summary>
    Task<GameView?> FindAsync(string gameId, CancellationToken cancellationToken);
}

/// <summary>Follows every game with one stream, however many people are watching.</summary>
/// <remarks>
/// The memory is only a copy. It is filled again from the snapshot at the start of each stream.
/// </remarks>
public sealed partial class GameFeed(UpdateService.UpdateServiceClient client, ILogger<GameFeed> logger)
    : BackgroundService, IGameFeed
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<string, GameView> _games = new();
    private volatile bool _isLive;

    public event Action<GameView?>? Changed;

    public IReadOnlyCollection<GameView> Games => [.. _games.Values];

    public bool IsLive => _isLive;

    public async Task<GameView?> FindAsync(string gameId, CancellationToken cancellationToken)
    {
        if (_games.TryGetValue(gameId, out var known))
        {
            return known;
        }

        // Not in progress, but its final scores may still be stored. The first message of a stream is the whole game.
        try
        {
            using var stream = client.WatchGame(
                new() { GameId = gameId }, deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: cancellationToken);

            return await stream.ResponseStream.MoveNext(cancellationToken) ? stream.ResponseStream.Current : null;
        }
        catch (RpcException e) when (e.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument)
        {
            return null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var stream = client.WatchAllGames(new(), cancellationToken: stoppingToken);
                await foreach (var update in stream.ResponseStream.ReadAllAsync(stoppingToken))
                {
                    Apply(update);
                }
            }
            catch (Exception e) when (e is RpcException or OperationCanceledException)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                LogDisconnected(e.Message);
            }

            _isLive = false;
            Changed?.Invoke(null);
            await Task.Delay(RetryDelay, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void Apply(GamesUpdate update)
    {
        if (update.Snapshot)
        {
            // Any game that is missing from the snapshot has ended.
            var current = update.Games.Select(game => game.GameId).ToHashSet();
            foreach (var gameId in _games.Keys.Where(id => !current.Contains(id)))
            {
                _games.TryRemove(gameId, out _);
            }
        }

        foreach (var game in update.Games)
        {
            if (game.Ended)
            {
                _games.TryRemove(game.GameId, out _);
            }
            else
            {
                _games[game.GameId] = game;
            }
        }

        if (update.Snapshot)
        {
            _isLive = true;
            LogConnected(update.Games.Count);
            Changed?.Invoke(null);
            return;
        }

        foreach (var game in update.Games)
        {
            Changed?.Invoke(game);
        }
    }

    [LoggerMessage(LogLevel.Information, "Following the game service, which has {Games} games in progress")]
    private partial void LogConnected(int games);

    [LoggerMessage(LogLevel.Warning, "Lost the stream from the game service, trying again: {Reason}")]
    private partial void LogDisconnected(string reason);
}
