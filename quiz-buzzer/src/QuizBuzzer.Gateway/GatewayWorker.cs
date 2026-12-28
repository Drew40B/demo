using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Gateway;

/// <summary>Runs the parts of the gateway, and passes messages from the broker to them.</summary>
/// <remarks>
/// <code>
/// press:   broker -> PressForwarder -> game service
/// state:   game service -> GameListener -> StatePublisher -> broker
/// status:  broker -> StatusReporter -> game service
///          broker -> StatePublisher, which replies with that buzzer's state
/// </code>
/// Nothing here is saved. After a restart, everything comes from the game service and the broker again.
/// </remarks>
public sealed partial class GatewayWorker(
    IBrokerConnection broker,
    IPressForwarder presses,
    IStatePublisher states,
    IStatusReporter statuses,
    IGameListener games,
    ILogger<GatewayWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopAll = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        Task[] parts =
        [
            broker.RunAsync(OnMessage, states.OnBrokerConnected, stopAll.Token),
            presses.RunAsync(stopAll.Token),
            states.RunAsync(stopAll.Token),
            statuses.RunAsync(stopAll.Token),
            games.RunAsync(stopAll.Token),
        ];

        // Each part handles the failures it expects. If one ends anyway, stop the rest and let the service restart,
        // instead of carrying on with a part missing.
        await Task.WhenAny(parts);
        await stopAll.CancelAsync();
        await Task.WhenAll(parts);
    }

    private void OnMessage(BrokerMessage message)
    {
        var (buzzerId, kind) = BuzzerTopics.Parse(message.Topic);
        switch (kind)
        {
            case "press":
                presses.OnPress(buzzerId, message);
                break;
            case "status":
                LogStatus(buzzerId, message.Text);
                statuses.OnStatus(buzzerId, message.Text == BuzzerStatus.Online);
                if (message.Text == BuzzerStatus.Online)
                {
                    states.OnBuzzerOnline(buzzerId);
                }

                break;
        }
    }

    [LoggerMessage(LogLevel.Information, "Buzzer {BuzzerId} is {Status}")]
    private partial void LogStatus(string buzzerId, string status);
}
