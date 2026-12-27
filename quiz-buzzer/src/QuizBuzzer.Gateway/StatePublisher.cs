using System.Threading.Channels;
using QuizBuzzer.Contracts;
using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Gateway;

/// <summary>Tells each buzzer its state whenever it changes, or whenever the buzzer may have missed it.</summary>
public interface IStatePublisher
{
    void OnGamesChanged(GamesUpdate update);

    void OnBuzzerOnline(string buzzerId);

    void OnBrokerConnected();

    /// <summary>Publishes states until cancelled. The other methods only add work for this one.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>Handles one event at a time, so that an older state can never be published after a newer one.</summary>
public sealed partial class StatePublisher(IBrokerConnection broker, ILogger<StatePublisher> logger) : IStatePublisher
{
    private readonly BuzzerStates _states = new();

    // Each event returns the states that need publishing.
    private readonly Channel<Func<IReadOnlyDictionary<string, BuzzerState>>> _events =
        Channel.CreateUnbounded<Func<IReadOnlyDictionary<string, BuzzerState>>>();

    public void OnGamesChanged(GamesUpdate update) => _events.Writer.TryWrite(() => _states.Update(update));

    public void OnBuzzerOnline(string buzzerId) => _events.Writer.TryWrite(() => _states.Repeat(buzzerId));

    public void OnBrokerConnected() => _events.Writer.TryWrite(_states.RepeatAll);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var getStates in _events.Reader.ReadAllAsync(cancellationToken))
            {
                // At once, so that everyone's round opens at the same time.
                await Task.WhenAll(getStates().Select(state => PublishAsync(state.Key, state.Value)));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The service is stopping.
        }
    }

    // A failure needs no handling here, because every state is published again after reconnecting.
    private async Task PublishAsync(string buzzerId, BuzzerState state)
    {
        var sent = await broker.PublishAsync(BuzzerTopics.State(buzzerId), MessageJson.Write(state), retain: true);
        LogPublished(buzzerId, state, sent);
    }

    [LoggerMessage(LogLevel.Information, "State for {BuzzerId}: {State} (sent: {Sent})")]
    private partial void LogPublished(string buzzerId, BuzzerState state, bool sent);
}
