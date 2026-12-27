using Grpc.Core;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Gateway;

/// <summary>Follows every game, and passes the changes to <see cref="IStatePublisher"/>.</summary>
public interface IGameListener
{
    /// <summary>Listens until cancelled.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>Follows games over gRPC, and starts again one second after any failure.</summary>
/// <remarks>Each new stream starts with a full snapshot, so nothing that happened in between is missed.</remarks>
public sealed partial class GameListener(
    UpdateService.UpdateServiceClient game, IStatePublisher states, ILogger<GameListener> logger) : IGameListener
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var stream = game.WatchAllGames(new(), cancellationToken: cancellationToken);
                await foreach (var update in stream.ResponseStream.ReadAllAsync(cancellationToken))
                {
                    if (update.Snapshot)
                    {
                        LogConnected(update.Games.Count);
                    }

                    states.OnGamesChanged(update);
                }
            }
            catch (Exception e) when (e is RpcException or OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                LogDisconnected(e.Message);
            }

            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(LogLevel.Information, "Following the game service, which has {Games} games in progress")]
    private partial void LogConnected(int games);

    [LoggerMessage(LogLevel.Warning, "Lost the stream from the game service, trying again: {Reason}")]
    private partial void LogDisconnected(string reason);
}
