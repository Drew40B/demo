using System.Collections.Concurrent;
using System.Threading.Channels;
using Grpc.Core;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Gateway;

/// <summary>Tells the game service which buzzers are connected, so that the host can see it.</summary>
public interface IStatusReporter
{
    /// <summary>Accepts a status and returns immediately.</summary>
    void OnStatus(string buzzerId, bool online);

    /// <summary>Sends the accepted statuses until cancelled.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>Sends one status at a time, and tries again after a failure, so that the last one always arrives.</summary>
/// <remarks>
/// Only the latest status of each buzzer waits to be sent. A buzzer that keeps connecting and disconnecting therefore
/// cannot build up a queue.
/// </remarks>
public sealed partial class StatusReporter(BuzzerService.BuzzerServiceClient game, ILogger<StatusReporter> logger)
    : IStatusReporter
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<string, bool> _waiting = new();

    // Only says that something is waiting, so one signal is enough for any number of statuses.
    private readonly Channel<bool> _signal =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void OnStatus(string buzzerId, bool online)
    {
        _waiting[buzzerId] = online;
        _signal.Writer.TryWrite(true);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var _ in _signal.Reader.ReadAllAsync(cancellationToken))
            {
                foreach (var buzzerId in _waiting.Keys)
                {
                    if (_waiting.TryRemove(buzzerId, out var online))
                    {
                        await SendAsync(buzzerId, online, cancellationToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The service is stopping.
        }
    }

    private async Task SendAsync(string buzzerId, bool online, CancellationToken cancellationToken)
    {
        try
        {
            await game.ReportStatusAsync(
                new() { BuzzerId = buzzerId, Online = online },
                deadline: DateTime.UtcNow + Timeout,
                cancellationToken: cancellationToken);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.InvalidArgument)
        {
            // Trying again would not help.
            LogRefused(buzzerId, e.Status);
        }
        catch (RpcException e) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailed(buzzerId, e.Status);
            // Unless a newer status has arrived meanwhile.
            _waiting.TryAdd(buzzerId, online);
            await Task.Delay(RetryDelay, cancellationToken);
            _signal.Writer.TryWrite(true);
        }
        catch (RpcException)
        {
            // The service is stopping.
        }
    }

    [LoggerMessage(LogLevel.Error, "The game service refused the status of {BuzzerId}: {Status}")]
    private partial void LogRefused(string buzzerId, Status status);

    [LoggerMessage(LogLevel.Warning, "Could not report the status of {BuzzerId}, trying again: {Status}")]
    private partial void LogFailed(string buzzerId, Status status);
}
