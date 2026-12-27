using Microsoft.Extensions.Logging.Abstractions;
using QuizBuzzer.Game.Presses;
using QuizBuzzer.Game.Storage;
using QuizBuzzer.Game.Tests;
using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

[assembly: AssemblyFixture(typeof(RedisFixture))]

namespace QuizBuzzer.Game.Tests;

/// <summary>One copy of the game service, with its own connection to Redis.</summary>
public sealed record ServiceCopy(IConnectionMultiplexer Redis, IGameStore Store, IWinnerSelector Selector, IGameActions Actions);

/// <summary>
/// A real Redis, started once for all tests. Tests share it safely by using new games and buzzer IDs.
/// </summary>
public sealed class RedisFixture : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:8.12.2-alpine").Build();
    private readonly List<IConnectionMultiplexer> _connections = [];

    /// <summary>Two copies of the service, for testing simultaneous changes.</summary>
    public ServiceCopy First { get; private set; } = null!;

    public ServiceCopy Second { get; private set; } = null!;

    /// <summary>For tests that start the whole service.</summary>
    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        First = await StartCopyAsync();
        Second = await StartCopyAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    // Builds the same objects as AddGame, but with a separate connection for each copy.
    private async Task<ServiceCopy> StartCopyAsync()
    {
        var redis = await ConnectionMultiplexer.ConnectAsync(ConnectionString);
        _connections.Add(redis);
        var store = new GameStore(redis, NullLogger<GameStore>.Instance);
        var selector = new FirstPressWinnerSelector(redis);

        return new(redis, store, selector, new GameActions(store, selector, NullLogger<GameActions>.Instance));
    }
}
