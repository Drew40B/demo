using QuizBuzzer.Game.Presses;
using QuizBuzzer.Game.Storage;
using StackExchange.Redis;

namespace QuizBuzzer.Game;

/// <summary>Registers the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds the Redis connection, using the connection string named "Redis".</summary>
    /// <remarks>
    /// One connection is shared by the whole service. It is created when first needed, so the health
    /// endpoint works even without a connection string.
    /// </remarks>
    public static IServiceCollection AddRedis(this IServiceCollection services) =>
        services.AddSingleton<IConnectionMultiplexer>(provider =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Redis")
                ?? throw new InvalidOperationException("Connection string 'Redis' is not set.");
            var options = ConfigurationOptions.Parse(connectionString);

            // Start even if Redis is down, and keep trying to connect in the background.
            options.AbortOnConnectFail = false;

            return ConnectionMultiplexer.Connect(options);
        });

    /// <summary>Adds the game actions and what they depend on. Needs <see cref="AddRedis"/>.</summary>
    /// <remarks>These can be singletons because they keep no game state: it is all in Redis.</remarks>
    public static IServiceCollection AddGame(this IServiceCollection services) =>
        services
            .AddSingleton<IGameStore, GameStore>()
            .AddSingleton<IWinnerSelector, FirstPressWinnerSelector>()
            .AddSingleton<IGameActions, GameActions>();
}
