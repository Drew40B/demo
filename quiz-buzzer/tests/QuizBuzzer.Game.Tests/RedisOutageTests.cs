using Grpc.Core;
using Xunit;

namespace QuizBuzzer.Game.Tests;

/// <summary>Uses the game service while Redis is down. A separate class, so that its waits overlap other tests.</summary>
public class RedisOutageTests
{
    [Fact]
    public async Task Clients_are_told_to_try_again_when_Redis_is_down()
    {
        // Nothing listens on this port. The timeouts are short because every call has to wait for them.
        await using var server = new GameServer("127.0.0.1:1,connectTimeout=500,syncTimeout=500,asyncTimeout=500");
        var cancel = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(30);

        var action = server.Host.CreateGameAsync(new(), deadline: deadline, cancellationToken: cancel);
        using var watch = server.Updates.WatchAllGames(new(), deadline: deadline, cancellationToken: cancel);
        var errors = await Task.WhenAll(
            Assert.ThrowsAsync<RpcException>(() => action.ResponseAsync),
            Assert.ThrowsAsync<RpcException>(() => watch.ResponseStream.MoveNext(cancel)));

        Assert.All(errors, error => Assert.Equal(StatusCode.Unavailable, error.StatusCode));
    }
}
