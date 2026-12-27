using Grpc.Core;
using QuizBuzzer.Contracts;
using QuizBuzzer.Game.Rules;
using QuizBuzzer.Game.Updates;
using static QuizBuzzer.Game.Api.Messages;

namespace QuizBuzzer.Game.Api;

/// <summary>Tells the device gateway and web app about games, and streams live updates to them.</summary>
public sealed partial class UpdateApi(
    IGameActions actions, IGameWatcher watcher, IHostApplicationLifetime lifetime, ILogger<UpdateApi> logger)
    : UpdateService.UpdateServiceBase
{
    public override async Task<GameView> GetGame(GetGameRequest request, ServerCallContext context)
    {
        var game = await actions.FindGameAsync(Require(request.GameId, "game_id"));

        return game?.ToView() ?? throw new GameRuleException(GameRuleViolation.GameNotFound);
    }

    // Runs until the client leaves or the service stops. Without the last of these, open streams would hold up
    // every shutdown until it timed out.
    public override async Task WatchAllGames(
        WatchAllGamesRequest request, IServerStreamWriter<GamesUpdate> responseStream, ServerCallContext context)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken, lifetime.ApplicationStopping);
        LogStreamStarted(context.Peer);
        var outcome = "failed";
        try
        {
            var snapshot = true;
            await foreach (var games in watcher.WatchAllGamesAsync(stopping.Token))
            {
                var update = new GamesUpdate { Snapshot = snapshot, Games = { games.Select(g => g.ToView()) } };
                await responseStream.WriteAsync(update, stopping.Token);
                snapshot = false;
            }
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
            LogStreamFinished(context.Peer, outcome);
        }
    }

    [LoggerMessage(LogLevel.Information, "Stream of updates to {Peer} started")]
    private partial void LogStreamStarted(string peer);

    [LoggerMessage(LogLevel.Information, "Stream of updates to {Peer} finished: {Outcome}")]
    private partial void LogStreamFinished(string peer, string outcome);
}
