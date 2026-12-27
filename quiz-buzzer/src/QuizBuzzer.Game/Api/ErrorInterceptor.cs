using Grpc.Core;
using Grpc.Core.Interceptors;
using QuizBuzzer.Game.Rules;
using StackExchange.Redis;

namespace QuizBuzzer.Game.Api;

/// <summary>Turns exceptions into the gRPC errors described in game.proto.</summary>
/// <remarks>
/// Any other exception is a bug. gRPC logs it and tells the client only that something went wrong.
/// </remarks>
public sealed partial class ErrorInterceptor(ILogger<ErrorInterceptor> logger) : Interceptor
{
    /// <summary>The trailer that holds the name of a <see cref="GameRuleViolation"/>.</summary>
    public const string ViolationTrailer = "game-rule-violation";

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (Exception e) when (ToRPCException(e) is { } error)
        {
            LogIfUnavailable(error, e, context);
            throw error;
        }
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            await continuation(request, responseStream, context);
        }
        catch (Exception e) when (ToRPCException(e) is { } error)
        {
            LogIfUnavailable(error, e, context);
            throw error;
        }
    }

    private static RpcException? ToRPCException(Exception exception) => exception switch
    {
        GameRuleException e => new RpcException(
            new Status(
                e.Violation == GameRuleViolation.GameNotFound ? StatusCode.NotFound : StatusCode.FailedPrecondition,
                e.Message),
            new Metadata { { ViolationTrailer, e.Violation.ToString() } }),
        // Redis timeouts have their own type, which is not a RedisException.
        RedisConnectionException or RedisTimeoutException =>
            new RpcException(new Status(StatusCode.Unavailable, "Game storage cannot be reached.")),
        _ => null,
    };

    // The client is told only that storage is unavailable, so the cause must be logged here. Refused host
    // actions are logged by GameActions.
    private void LogIfUnavailable(RpcException error, Exception cause, ServerCallContext context)
    {
        if (error.StatusCode == StatusCode.Unavailable)
        {
            LogRedisUnavailable(cause, context.Method);
        }
    }

    [LoggerMessage(LogLevel.Error, "{Method} failed because Redis cannot be reached")]
    private partial void LogRedisUnavailable(Exception cause, string method);
}
