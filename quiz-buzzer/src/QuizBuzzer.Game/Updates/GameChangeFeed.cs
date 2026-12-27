using QuizBuzzer.Game.Storage;
using StackExchange.Redis;

namespace QuizBuzzer.Game.Updates;

/// <summary>Reports which games have changed, whichever copy of the service changed them.</summary>
public interface IGameChangeFeed
{
    /// <summary>Starts collecting changes. None made after this returns are missed while Redis is reachable.</summary>
    Task<IGameChangeSubscription> SubscribeAsync();
}

/// <summary>One listener's changes. Disposing it stops listening.</summary>
public interface IGameChangeSubscription : IAsyncDisposable
{
    /// <summary>
    /// Waits for a change, then returns the IDs of all games changed since the last call. Returns nothing if
    /// it is time to check every game anyway, see <see cref="GameChangeFeed.RecheckInterval"/>.
    /// </summary>
    Task<IReadOnlySet<string>> WaitAsync(CancellationToken cancellationToken);
}

/// <summary>Listens to the Redis channel on which every stored change is announced.</summary>
public sealed class GameChangeFeed(IConnectionMultiplexer redis) : IGameChangeFeed
{
    /// <summary>How long to wait for a change before asking the listener to check for itself.</summary>
    /// <remarks>
    /// Redis does not store announcements, so any made while the connection is down are lost. The regular
    /// check means that a listener catches up instead of showing an old state until the next change.
    /// </remarks>
    public static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(5);

    public async Task<IGameChangeSubscription> SubscribeAsync() =>
        new Subscription(await redis.GetSubscriber().SubscribeAsync(GameKeys.Changes));

    // Each queue is separate, but they all share one Redis subscription.
    private sealed class Subscription(ChannelMessageQueue queue) : IGameChangeSubscription
    {
        // A fixed schedule, so that steady changes to one game cannot postpone the check of the others.
        private DateTimeOffset _nextRecheck = DateTimeOffset.UtcNow + RecheckInterval;

        public async Task<IReadOnlySet<string>> WaitAsync(CancellationToken cancellationToken)
        {
            var changed = new HashSet<string>();
            var remaining = _nextRecheck - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(remaining);
                try
                {
                    changed.Add((await queue.ReadAsync(timeout.Token)).Message.ToString());

                    // Take everything that is waiting, so that a slow listener skips straight to the latest state.
                    while (queue.TryRead(out var message))
                    {
                        changed.Add(message.Message.ToString());
                    }

                    return changed;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Nothing changed before the recheck was due.
                }
            }

            _nextRecheck = DateTimeOffset.UtcNow + RecheckInterval;

            return changed;
        }

        public async ValueTask DisposeAsync() => await queue.UnsubscribeAsync();
    }
}
