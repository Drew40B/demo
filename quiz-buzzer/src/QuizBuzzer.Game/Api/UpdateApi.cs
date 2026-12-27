using Grpc.Core;
using QuizBuzzer.Contracts;
using QuizBuzzer.Game.Updates;
using static QuizBuzzer.Game.Api.Messages;

namespace QuizBuzzer.Game.Api;

/// <summary>Streams live updates to the device gateway and web app.</summary>
public sealed partial class UpdateApi(
    IGameWatcher watcher, IHostApplicationLifetime lifetime, ILogger<UpdateApi> logger)
    : UpdateService.UpdateServiceBase
{
    public override Task WatchGame(
        WatchGameRequest request, IServerStreamWriter<GameView> responseStream, ServerCallContext context)
    {
        var gameId = Require(request.GameId, "game_id");

        return StreamAsync(context, async stopping =>
        {
            await foreach (var game in watcher.WatchGameAsync(gameId, stopping))
            {
                await responseStream.WriteAsync(game.ToView(), stopping);
            }
        });
    }

    public override Task WatchAllGames(
        WatchAllGamesRequest request, IServerStreamWriter<GamesUpdate> responseStream, ServerCallContext context) =>
        StreamAsync(context, async stopping =>
        {
            var snapshot = true;
            await foreach (var games in watcher.WatchAllGamesAsync(stopping))
            {
                var update = new GamesUpdate { Snapshot = snapshot, Games = { games.Select(g => g.ToView()) } };
                await responseStream.WriteAsync(update, stopping);
                snapshot = false;
            }
        });

    // Runs a stream until it finishes, the client leaves or the service stops. Without the last of these,
    // open streams would hold up every shutdown until it timed out.
    private async Task StreamAsync(ServerCallContext context, Func<CancellationToken, Task> stream)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken, lifetime.ApplicationStopping);
        LogStreamStarted(context.Method, context.Peer);
        var outcome = "failed";
        try
        {
            await stream(stopping.Token);
            outcome = "game ended";
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            // There is nobody left to tell.
            outcome = "client left";
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            outcome = "service stopping";
            throw new RpcException(new Status(StatusCode.Unavailable, "The service is stopping."));
        }
        finally
        {
            LogStreamFinished(context.Method, context.Peer, outcome);
        }
    }

    [LoggerMessage(LogLevel.Information, "{Method} stream to {Peer} started")]
    private partial void LogStreamStarted(string method, string peer);

    [LoggerMessage(LogLevel.Information, "{Method} stream to {Peer} finished: {Outcome}")]
    private partial void LogStreamFinished(string method, string peer, string outcome);
}
