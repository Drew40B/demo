using System.Diagnostics;
using Microsoft.Extensions.Options;
using QuizBuzzer.Certificates;
using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Emulator;

/// <summary>A buzzer in software. It connects to the broker as a physical one does.</summary>
public interface IEmulatedBuzzer : IAsyncDisposable
{
    string Id { get; }

    /// <summary>The latest state from the gateway. Unassigned until the first one arrives.</summary>
    BuzzerState State { get; }

    /// <summary>Whether any state has arrived. If not, the buzzer may be in a game without knowing it.</summary>
    bool HasState { get; }

    /// <summary>Called after each new state, from any thread.</summary>
    event Action<BuzzerState>? StateChanged;

    /// <summary>Stays connected to the broker until cancelled.</summary>
    Task RunAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Presses the button. Returns whether a press was sent, which it is not if the buzzer is closed or offline.
    /// </summary>
    Task<bool> PressAsync();
}

/// <summary>Creates emulated buzzers.</summary>
public interface IEmulatedBuzzerFactory
{
    /// <summary>The IDs that have a certificate, in order. This is the most buzzers that there can be.</summary>
    IReadOnlyList<string> Ids { get; }

    /// <summary>Creates the buzzer with this ID, which must have a certificate.</summary>
    IEmulatedBuzzer Create(string buzzerId);
}

/// <summary>Gives each buzzer its own certificate and connection.</summary>
public sealed class EmulatedBuzzerFactory(IOptions<EmulatorSettings> settings, ILoggerFactory loggers)
    : IEmulatedBuzzerFactory
{
    // The folder also holds the emulator's own certificate.
    public IReadOnlyList<string> Ids { get; } =
    [
        .. Directory.EnumerateDirectories(settings.Value.CertificatesPath, "web-*")
            .Select(folder => Path.GetFileName(folder)!)
            .Order(StringComparer.Ordinal),
    ];

    public IEmulatedBuzzer Create(string buzzerId)
    {
        var certificates = ServiceCertificates.Load(Path.Combine(settings.Value.CertificatesPath, buzzerId));
        var client = new BrokerClient(buzzerId, [BuzzerTopics.State(buzzerId)], BuzzerTopics.Status(buzzerId));
        var broker = new BrokerConnection(
            new(settings.Value.BrokerHost), client, certificates, loggers.CreateLogger<BrokerConnection>());

        return new EmulatedBuzzer(buzzerId, broker, loggers.CreateLogger<EmulatedBuzzer>());
    }
}

/// <summary>Knows only what a physical buzzer does: its ID, its own certificate and the state it is sent.</summary>
public sealed partial class EmulatedBuzzer(string id, IBrokerConnection broker, ILogger<EmulatedBuzzer> logger)
    : IEmulatedBuzzer
{
    private static readonly Current Unknown = new(BuzzerState.Unassigned, 0);

    // Replaced as a whole, so that a press never combines one round's ID with another's opening time.
    private volatile Current _current = Unknown;

    public event Action<BuzzerState>? StateChanged;

    public string Id => id;

    public BuzzerState State => _current.State;

    public bool HasState => _current != Unknown;

    public Task RunAsync(CancellationToken cancellationToken) =>
        broker.RunAsync(OnMessage, () => { }, cancellationToken);

    public async Task<bool> PressAsync()
    {
        var (state, openedAt) = _current;
        if (!state.Open || state.RoundId is null)
        {
            return false;
        }

        var reaction = (uint)Stopwatch.GetElapsedTime(openedAt).TotalMilliseconds;
        var sent = await broker.PublishAsync(
            BuzzerTopics.Press(id), MessageJson.Write(new PressMessage(state.RoundId, reaction)), retain: false);
        LogPressed(id, state.RoundId, reaction, sent);

        return sent;
    }

    public ValueTask DisposeAsync() => broker.DisposeAsync();

    private void OnMessage(BrokerMessage message)
    {
        if (MessageJson.Read<BuzzerState>(message.Text) is not { } state)
        {
            LogInvalidState(id);
            return;
        }

        // The same round can be announced again, for example after reconnecting. Its opening time stays the same.
        var (before, openedAt) = _current;
        var sameRound = before.Open && before.RoundId == state.RoundId;
        _current = new(state, sameRound ? openedAt : Stopwatch.GetTimestamp());
        LogState(id, state);
        StateChanged?.Invoke(state);
    }

    private sealed record Current(BuzzerState State, long OpenedAt);

    [LoggerMessage(LogLevel.Information, "{BuzzerId} is now {State}")]
    private partial void LogState(string buzzerId, BuzzerState state);

    [LoggerMessage(LogLevel.Information, "{BuzzerId} pressed in round {RoundId} after {ReactionMs} ms (sent: {Sent})")]
    private partial void LogPressed(string buzzerId, string roundId, uint reactionMs, bool sent);

    [LoggerMessage(LogLevel.Warning, "{BuzzerId} ignored a state that is not valid")]
    private partial void LogInvalidState(string buzzerId);
}
