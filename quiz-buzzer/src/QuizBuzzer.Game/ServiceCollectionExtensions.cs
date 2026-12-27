using System.Net;
using QuizBuzzer.Certificates;
using QuizBuzzer.Game.Access;
using QuizBuzzer.Game.Api;
using QuizBuzzer.Game.Presses;
using QuizBuzzer.Game.Storage;
using QuizBuzzer.Game.Updates;
using StackExchange.Redis;

namespace QuizBuzzer.Game;

/// <summary>Registers and maps the services that Program.cs needs.</summary>
public static partial class ServiceCollectionExtensions
{
    /// <summary>Adds this service's certificates, from the folder in the setting "Certificates:Path".</summary>
    public static IServiceCollection AddCertificates(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            var folder = configuration["Certificates:Path"];
            if (folder is null)
            {
                throw new InvalidOperationException("Setting 'Certificates:Path' is not set.");
            }

            return ServiceCertificates.Load(folder);
        });

        return services;
    }

    /// <summary>Adds the Redis connection, using the connection string named "Redis".</summary>
    /// <remarks>
    /// One connection is shared by the whole service. It is created when first needed, so the health
    /// endpoint works even without a connection string. With "ssl=true" in the connection string, it is
    /// encrypted and uses this service's certificate instead of a password.
    /// </remarks>
    public static IServiceCollection AddRedis(this IServiceCollection services) =>
        services.AddSingleton<IConnectionMultiplexer>(provider =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Redis")
                ?? throw new InvalidOperationException("Connection string 'Redis' is not set.");
            var options = ConfigurationOptions.Parse(connectionString);

            // Start even if Redis is down, and keep trying to connect in the background.
            options.AbortOnConnectFail = false;

            if (options.Ssl)
            {
                options.SslClientAuthenticationOptions =
                    provider.GetRequiredService<ServiceCertificates>().CreateClientOptions;
            }

            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("QuizBuzzer.Game.Redis");
            var redis = ConnectionMultiplexer.Connect(options);
            redis.ConnectionFailed += (_, e) =>
                LogConnectionFailed(logger, e.Exception, e.ConnectionType, e.EndPoint, e.FailureType);
            redis.ConnectionRestored += (_, e) => LogConnectionRestored(logger, e.ConnectionType, e.EndPoint);

            // The events above are not raised for a connection that failed before they were attached.
            if (!redis.IsConnected)
            {
                LogNotConnected(logger);
            }

            return redis;
        });

    /// <summary>Adds the game actions and what they depend on. Needs <see cref="AddRedis"/>.</summary>
    /// <remarks>These can be singletons because they keep no game state: it is all in Redis.</remarks>
    public static IServiceCollection AddGame(this IServiceCollection services) =>
        services
            .AddSingleton<IGameStore, GameStore>()
            .AddSingleton<IWinnerSelector, FirstPressWinnerSelector>()
            .AddSingleton<IGameActions, GameActions>()
            .AddSingleton<IGameChangeFeed, GameChangeFeed>()
            .AddSingleton<IGameWatcher, GameWatcher>();

    /// <summary>Adds gRPC, with errors translated for clients. Needs <see cref="AddGame"/>.</summary>
    public static IServiceCollection AddGameApi(this IServiceCollection services)
    {
        services.AddGrpc(options => options.Interceptors.Add<ErrorInterceptor>());

        return services;
    }

    /// <summary>Makes the gRPC operations in game.proto available.</summary>
    public static void MapGameApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGrpcService<PressApi>().RequireAuthorization(CallerAccess.SubmitPresses);
        endpoints.MapGrpcService<HostApi>().RequireAuthorization(CallerAccess.ControlGames);
        endpoints.MapGrpcService<UpdateApi>().RequireAuthorization(CallerAccess.WatchGames);
    }

    // Redis uses one connection for commands (Interactive) and another for announcements (Subscription).
    [LoggerMessage(LogLevel.Error, "Redis {ConnectionType} connection to {EndPoint} failed: {FailureType}")]
    private static partial void LogConnectionFailed(
        ILogger logger, Exception? cause, ConnectionType connectionType, EndPoint? endPoint, ConnectionFailureType failureType);

    [LoggerMessage(LogLevel.Information, "Redis {ConnectionType} connection to {EndPoint} restored")]
    private static partial void LogConnectionRestored(ILogger logger, ConnectionType connectionType, EndPoint? endPoint);

    [LoggerMessage(LogLevel.Error, "Redis could not be reached at startup. Still trying to connect")]
    private static partial void LogNotConnected(ILogger logger);
}
