using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Exceptions;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using QuizBuzzer.Certificates;

namespace QuizBuzzer.Mqtt;

/// <summary>A connection to the broker that comes back by itself after a failure.</summary>
public interface IBrokerConnection : IAsyncDisposable
{
    /// <summary>
    /// Stays connected until cancelled. Calls <paramref name="onMessage"/> for each message, one at a time, so it
    /// must be quick. Calls <paramref name="onConnected"/> after each connection, including the first.
    /// </summary>
    Task RunAsync(Action<BrokerMessage> onMessage, Action onConnected, CancellationToken cancellationToken);

    /// <summary>Sends a message and waits for the broker to accept it. Returns false if it could not be sent.</summary>
    /// <param name="topic">Where to send it.</param>
    /// <param name="text">The message.</param>
    /// <param name="retain">Whether the broker keeps the message for clients that connect later.</param>
    Task<bool> PublishAsync(string topic, string text, bool retain);
}

/// <summary>A message from the broker.</summary>
/// <param name="Topic">Where it was sent.</param>
/// <param name="Text">The message.</param>
/// <param name="Retained">Whether it is an old message that the broker kept, instead of one sent just now.</param>
public sealed record BrokerMessage(string Topic, string Text, bool Retained);

/// <summary>Where the broker is.</summary>
public sealed record BrokerAddress(string Host, int Port = 8883);

/// <summary>What one client does with its connection.</summary>
/// <param name="Name">The name in its certificate, which is also its MQTT client ID.</param>
/// <param name="Subscriptions">The topics it listens to.</param>
/// <param name="StatusTopic">Where to announce that it is online or offline, if anywhere.</param>
public sealed record BrokerClient(string Name, IReadOnlyList<string> Subscriptions, string? StatusTopic = null);

/// <summary>Connects with a certificate, and reconnects one second after any failure.</summary>
public sealed partial class BrokerConnection(
    BrokerAddress address, BrokerClient client, ServiceCertificates certificates, ILogger<BrokerConnection> logger)
    : IBrokerConnection
{
    /// <summary>The name in the broker's certificate, which is the same wherever the broker runs.</summary>
    public const string BrokerName = "mqtt.quizbuzzer.internal";

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly IMqttClient _mqtt = new MqttClientFactory().CreateMqttClient();

    public async Task RunAsync(Action<BrokerMessage> onMessage, Action onConnected, CancellationToken cancellationToken)
    {
        _mqtt.ApplicationMessageReceivedAsync += args =>
        {
            var message = args.ApplicationMessage;
            onMessage(new(message.Topic, message.ConvertPayloadToString() ?? "", message.Retain));

            return Task.CompletedTask;
        };

        while (!cancellationToken.IsCancellationRequested)
        {
            // Completed by the library when the connection is lost, for whatever reason.
            var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task OnDisconnected(MqttClientDisconnectedEventArgs args)
            {
                disconnected.TrySetResult(args.Exception?.Message ?? args.Reason.ToString());

                return Task.CompletedTask;
            }

            _mqtt.DisconnectedAsync += OnDisconnected;
            try
            {
                await ConnectAsync(cancellationToken);
                LogConnected(client.Name);
                onConnected();
                LogDisconnected(client.Name, await disconnected.Task.WaitAsync(cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e) when (IsConnectionFailure(e))
            {
                LogConnectFailed(client.Name, e.Message);
                await DisconnectAsync();
            }
            finally
            {
                _mqtt.DisconnectedAsync -= OnDisconnected;
            }

            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // The broker announces only connections that are lost, so announce a deliberate one here.
        if (client.StatusTopic is not null && _mqtt.IsConnected)
        {
            await PublishAsync(client.StatusTopic, BuzzerStatus.Offline, retain: true);
        }

        await DisconnectAsync();
    }

    public async Task<bool> PublishAsync(string topic, string text, bool retain)
    {
        // A message is never saved to send later, because a late press would be wrong.
        if (!_mqtt.IsConnected)
        {
            return false;
        }

        try
        {
            // At least once: the broker confirms each message.
            var result = await _mqtt.PublishStringAsync(topic, text, MqttQualityOfServiceLevel.AtLeastOnce, retain);
            if (!result.IsSuccess)
            {
                LogPublishRefused(client.Name, topic, result.ReasonCode);
            }

            return result.IsSuccess;
        }
        catch (Exception e) when (IsConnectionFailure(e))
        {
            LogPublishFailed(client.Name, topic, e.Message);
            // It is unclear what the broker received, so start again with a new connection.
            await DisconnectAsync();

            return false;
        }
    }

    public ValueTask DisposeAsync()
    {
        _mqtt.Dispose();

        return ValueTask.CompletedTask;
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var options = new MqttClientOptionsBuilder()
            // Version 5 reports when a message is refused. Earlier versions drop it silently.
            .WithProtocolVersion(MqttProtocolVersion.V500)
            .WithTcpServer(address.Host, address.Port)
            .WithClientId(client.Name)
            .WithTimeout(TimeSpan.FromSeconds(5))
            // How quickly each side notices that the other has gone without saying so.
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(10))
            .WithTlsOptions(tls => tls
                .UseTls()
                .WithTargetHost(BrokerName)
                .WithClientCertificates([certificates.Own])
                // Trust only our CA, not the public ones that the operating system trusts.
                .WithTrustChain([certificates.Authority])
                // Our CA has no service for looking up withdrawn certificates.
                .WithRevocationMode(X509RevocationMode.NoCheck));
        if (client.StatusTopic is not null)
        {
            // The broker sends this if the connection is lost.
            options = options
                .WithWillTopic(client.StatusTopic)
                .WithWillPayload(BuzzerStatus.Offline)
                .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithWillRetain();
        }

        await _mqtt.ConnectAsync(options.Build(), cancellationToken);

        var subscriptions = new MqttClientSubscribeOptionsBuilder();
        foreach (var topic in client.Subscriptions)
        {
            subscriptions.WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce);
        }

        await _mqtt.SubscribeAsync(subscriptions.Build(), cancellationToken);
        if (client.StatusTopic is not null)
        {
            await PublishAsync(client.StatusTopic, BuzzerStatus.Online, retain: true);
        }
    }

    private async Task DisconnectAsync()
    {
        try
        {
            await _mqtt.DisconnectAsync();
        }
        catch (Exception e) when (IsConnectionFailure(e))
        {
            // Already disconnected.
        }
    }

    // The library reports a timeout as a cancellation. A real cancellation is handled before this is used.
    private static bool IsConnectionFailure(Exception exception) =>
        exception is MqttCommunicationException or MqttClientNotConnectedException or OperationCanceledException
            or InvalidOperationException;

    [LoggerMessage(LogLevel.Information, "{Name} connected to the broker")]
    private partial void LogConnected(string name);

    [LoggerMessage(LogLevel.Warning, "{Name} lost its connection to the broker: {Reason}")]
    private partial void LogDisconnected(string name, string reason);

    [LoggerMessage(LogLevel.Warning, "{Name} could not connect to the broker: {Reason}")]
    private partial void LogConnectFailed(string name, string reason);

    [LoggerMessage(LogLevel.Warning, "{Name} could not send to {Topic}: {Reason}")]
    private partial void LogPublishFailed(string name, string topic, string reason);

    [LoggerMessage(LogLevel.Error, "The broker refused a message from {Name} to {Topic}: {Reason}")]
    private partial void LogPublishRefused(string name, string topic, MqttClientPublishReasonCode reason);
}
